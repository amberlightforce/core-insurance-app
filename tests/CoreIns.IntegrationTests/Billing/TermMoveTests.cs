using System.Net;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Bil.BillingSlice;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Bil;

/// <summary>
/// BO-BIL-02: attach and move a term between billing accounts: invoices and ledger balances follow the term, the TERM_MOVED entry nets to zero
/// across the two accounts (so the LA-02 control total is unchanged), a second identical move is a no-op, and a term with allocated receipts
/// is refused until the receipts are unallocated.
/// </summary>
public sealed class TermMoveTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Manager = "Staff.BillingManager";
    private const string Api = "/api/bil/v1/billing-accounts";
    private const string Net = "sum(CASE side WHEN 'DEBIT' THEN amount ELSE -amount END)";

    private BillingSlice _slice = null!;

    public async ValueTask InitializeAsync()
    {
        _slice = new BillingSlice(database);
        await _slice.SeedAsync();
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private async Task<(BoundPolicy Policy, string Account)> BusyAsync()
    {
        var policy = await _slice.BindAsync();
        await _slice.DrainAsync();
        var account = await _slice.ScalarAsync<string>($"SELECT billing_account_id::text FROM bil.billing_account WHERE payer_party_id = '{policy.PartyId}'");
        return (policy, account);
    }

    private async Task<string> EmptyAccountAsync(string template)
    {
        var party = await _slice.Policy.CreatePartyAsync();
        var id = Guid.CreateVersion7();
        await _slice.ScalarAsync<long>($"""
            WITH ins AS (
              INSERT INTO bil.billing_account (billing_account_id, legal_entity_id, jurisdiction, account_number, account_type, payer_party_id, currency, status, created_at, created_by, record_version)
              SELECT '{id}', legal_entity_id, jurisdiction, 'BA-T' || substr(replace('{id}', '-', ''), 1, 12), account_type, '{party}', currency, 'ACTIVE', now(), 'test', 1
              FROM bil.billing_account WHERE billing_account_id = '{template}'
              RETURNING 1)
            SELECT count(*) FROM ins
            """);
        return id.ToString();
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> Post(string op, object body, string roles = Manager) =>
        SendAsync(_slice.Client, HttpMethod.Post, $"{Api}/{op}", body, roles);

    /// <summary>Net debit per ledger account over both accounts (the transfer clearing left out): the fingerprint a move must keep.</summary>
    private async Task<string> CombinedNetAsync(string a, string b) => await _slice.ScalarAsync<string>($"""
        SELECT COALESCE(string_agg(account_code || ':' || n::text, ',' ORDER BY account_code), '')
        FROM (SELECT account_code, {Net} AS n FROM bil.ledger_line
              WHERE billing_account_id IN ('{a}', '{b}') AND account_code <> 'LA-20' GROUP BY account_code HAVING {Net} <> 0) s
        """);

    private async Task<string> AccountNetAsync(string account, string term) => await _slice.ScalarAsync<string>($"""
        SELECT COALESCE(string_agg(account_code || ':' || n::text, ',' ORDER BY account_code), '')
        FROM (SELECT account_code, {Net} AS n FROM bil.ledger_line
              WHERE billing_account_id = '{account}' AND term_id = '{term}' AND account_code <> 'LA-20' GROUP BY account_code HAVING {Net} <> 0) s
        """);

    private async Task<string> PlanAccountAsync(string term) => await _slice.ScalarAsync<string>($"SELECT billing_account_id::text FROM bil.plan_instance WHERE term_id = '{term}'");

    [Fact]
    public async Task BO_BIL_02_move_term_carries_invoices_and_balances_and_a_second_move_is_a_no_op()
    {
        var (policy, source) = await BusyAsync();
        var target = await EmptyAccountAsync(source);
        var before = await CombinedNetAsync(source, target);
        before.ShouldNotBeEmpty();
        var sourceNet = await AccountNetAsync(source, policy.TermId);

        // The class shares one database, so count the audit rows this move adds, not the total.
        var movesBefore = await _slice.ScalarAsync<long>("SELECT count(*) FROM plt.audit_event WHERE operation = 'bil.BillingAccount.moveTerm' AND outcome = 'Succeeded'");
        var (response, body) = await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = target, reason = "payer change" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["moved"]!.GetValue<bool>().ShouldBeTrue();
        body["balances"]!.AsArray().Count.ShouldBeGreaterThan(0);
        body.Text("ledgerEntryId").ShouldNotBeNullOrEmpty();

        (await PlanAccountAsync(policy.TermId)).ShouldBe(target);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.invoice WHERE term_id = '{policy.TermId}' AND billing_account_id <> '{target}'")).ShouldBe(0);
        (await AccountNetAsync(source, policy.TermId)).ShouldBe(string.Empty);
        (await AccountNetAsync(target, policy.TermId)).ShouldBe(sourceNet);
        (await CombinedNetAsync(source, target)).ShouldBe(before);
        (await _slice.ScalarAsync<decimal>($"SELECT COALESCE({Net}, 0) FROM bil.ledger_line WHERE account_code = 'LA-20'")).ShouldBe(0m);
        (await _slice.ScalarAsync<long>("SELECT count(*) FROM plt.audit_event WHERE operation = 'bil.BillingAccount.moveTerm' AND outcome = 'Succeeded'")).ShouldBe(movesBefore + 1);

        // Moving it to where it already is changes nothing and posts nothing.
        var lines = await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.ledger_line");
        var (again, noop) = await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = target });
        again.StatusCode.ShouldBe(HttpStatusCode.OK, noop?.ToJsonString());
        noop!["moved"]!.GetValue<bool>().ShouldBeFalse();
        (await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.ledger_line")).ShouldBe(lines);

        // And back again restores the original distribution.
        (await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = source })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AccountNetAsync(source, policy.TermId)).ShouldBe(sourceNet);
    }

    [Fact]
    public async Task BO_BIL_02_attach_is_only_for_a_term_without_history_and_move_checks_target_and_role()
    {
        var (policy, source) = await BusyAsync();
        var target = await EmptyAccountAsync(source);

        var (refused, problem) = await Post("attach-term", new { termId = policy.TermId, targetBillingAccountId = target });
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        problem.Text("code").ShouldBe("BIL-ERR-NOT-ELIGIBLE");

        (await Post("move-term", new { termId = Guid.NewGuid(), targetBillingAccountId = target })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = Guid.NewGuid() })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = target }, Billing)).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await _slice.ScalarAsync<long>($"WITH u AS (UPDATE bil.billing_account SET status = 'SUSPENDED' WHERE billing_account_id = '{target}' RETURNING 1) SELECT count(*) FROM u");
        var (suspended, body) = await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = target });
        suspended.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body?.ToJsonString());
        (await PlanAccountAsync(policy.TermId)).ShouldBe(source);
    }

    [Fact]
    public async Task BO_BIL_02_move_is_refused_while_receipts_are_allocated_and_works_after_unallocating()
    {
        var (policy, source) = await BusyAsync();
        var target = await EmptyAccountAsync(source);
        var invoice = await _slice.InvoiceOfAsync(policy.PolicyId);
        var total = invoice.Text("invoice.total.amount");
        var (paid, pay) = await _slice.PostAsync("/api/bil/v1/payments/take",
            new { billingAccountId = source, amount = new { amount = total, currency = "EUR" }, method = "BANK_TRANSFER", bankReference = Guid.NewGuid().ToString("N") });
        paid.StatusCode.ShouldBe(HttpStatusCode.Created, pay?.ToJsonString());
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.allocation WHERE term_id = '{policy.TermId}'")).ShouldBeGreaterThan(0);

        var (response, problem) = await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = target });
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        problem.Text("code").ShouldBe("BIL-ERR-HAS-ALLOCATIONS");

        var receiptId = pay.Text("receipt.receiptId");
        var (unallocated, body) = await _slice.PostAsync("/api/bil/v1/allocations/unallocate", new { receiptId, reasonCode = "MISAPPLIED", comment = "move" }, Manager);
        unallocated.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var (moved, result) = await Post("move-term", new { termId = policy.TermId, targetBillingAccountId = target });
        moved.StatusCode.ShouldBe(HttpStatusCode.OK, result?.ToJsonString());
    }
}
