using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Finance.Contracts;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Platform.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static CoreIns.IntegrationTests.Bil.BillingSlice;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Bil;

/// <summary>
/// BO-BIL-15b: account current. The statement of an intermediary for a month equals what its collection reports put in the ledger (receipts), it
/// stays live while the FIN period is open and is frozen (stored, unchanged by later reports) once the period is closed; disputing items holds
/// them, refuses a second dispute of the same item and unknown items.
/// </summary>
public sealed class AccountCurrentTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Report = "/api/bil/v1/intermediary-collections/report";
    private const string Api = "/api/bil/v1/account-currents";
    private BillingSlice _slice = null!;
    private string _producerCode = null!;

    public async ValueTask InitializeAsync()
    {
        _slice = new BillingSlice(database);
        await _slice.SeedAsync();
        _producerCode = await NewProducerAsync(_slice);
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private static object Money(decimal amount) => new { amount = amount.ToString(CultureInfo.InvariantCulture), currency = "EUR" };

    private static async Task<string> NewProducerAsync(BillingSlice slice)
    {
        var (_, party) = await SendAsync(slice.Client, HttpMethod.Post, "/api/pty/v1/parties", new
        {
            partyType = "ORGANISATION",
            organisation = new { legalName = "Statement Agency " + Guid.NewGuid().ToString("N")[..8], tradeName = "Agency" },
        });
        var (created, body) = await SendAsync(slice.Client, HttpMethod.Post, "/api/pty/v1/intermediaries", new
        {
            partyId = party.Text("party.partyId"),
            intermediaryType = "INSURANCE_AGENT",
            register = new
            {
                registerName = "Special register (synthetic)", chamber = "Chamber (synthetic)", registerNumber = "SYN-" + Guid.NewGuid().ToString("N")[..6],
                registrationCategory = "AGENT", registrationDate = "2020-01-15", registerStatus = "ACTIVE",
            },
            authorities = new { collectPremium = true, issueCoverNotes = false, bindWithinAuthority = true, serviceOnly = false },
            validFrom = "2026-01-01",
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        var (activated, active) = await SendAsync(slice.Client, HttpMethod.Patch, $"/api/pty/v1/intermediaries/{body.Text("intermediary.intermediaryId")}", new { status = "ACTIVE", expectedRecordVersion = 1 });
        activated.StatusCode.ShouldBe(HttpStatusCode.OK, active?.ToJsonString());
        return body.Text("intermediary.producerCode");
    }

    private static async Task<(BoundPolicy Policy, string InvoiceNumber)> BilledAsync(BillingSlice slice)
    {
        var policy = await slice.BindAsync();
        await slice.DrainAsync();
        var invoice = await slice.InvoiceOfAsync(policy.PolicyId);
        return (policy, invoice.Text("invoice.invoiceNumber"));
    }

    private static async Task ReportAsync(BillingSlice slice, string producer, string reference, params (string Invoice, decimal Amount)[] items)
    {
        var (response, body) = await slice.PostAsync(Report, new
        {
            producerCode = producer,
            reportRef = reference,
            reportDate = "2026-11-15",
            items = items.Select(i => new { invoiceNumber = i.Invoice, amount = Money(i.Amount) }).ToArray(),
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
    }

    private string OpenId => $"{_producerCode}~2026-11~EUR";

    [Fact]
    public async Task BO_BIL_15b_the_statement_balance_equals_the_ledger_of_the_reported_receipts()
    {
        var (policy, number) = await BilledAsync(_slice);
        await ReportAsync(_slice, _producerCode, "AC-001", (number, policy.Total), ("NO-SUCH-INVOICE", 20m));

        var (response, body) = await _slice.GetAsync($"{Api}/{Uri.EscapeDataString(OpenId)}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("statement.state").ShouldBe("OPEN");
        body.Text("statement.itemCount").ShouldBe("2");
        Amount(body!["statement"]!["premiumBilled"]).ShouldBe(policy.Total);
        Amount(body["statement"]!["commission"]).ShouldBe(0m);
        Amount(body["statement"]!["collected"]).ShouldBe(policy.Total + 20m);
        Amount(body["statement"]!["balance"]).ShouldBe(-20m);

        var ledger = await _slice.ScalarAsync<decimal>(
            "SELECT coalesce(sum(r.amount), 0) FROM bil.receipt r JOIN bil.intermediary_collection_line l ON l.receipt_id = r.receipt_id "
            + $"JOIN bil.intermediary_collection c ON c.collection_id = l.collection_id WHERE c.producer_code = '{_producerCode}'");
        Amount(body["statement"]!["collected"]).ShouldBe(ledger);
        body["items"]!.AsArray().Count.ShouldBe(2);

        (await _slice.GetAsync($"{Api}/{Uri.EscapeDataString(_producerCode + "~2026-10~EUR")}")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _slice.GetAsync($"{Api}/not-a-statement")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BO_BIL_15b_the_list_filters_by_producer_and_month()
    {
        var (policy, number) = await BilledAsync(_slice);
        await ReportAsync(_slice, _producerCode, "AC-LIST", (number, policy.Total));

        var (_, all) = await _slice.GetAsync($"{Api}?producerCode={Uri.EscapeDataString(_producerCode)}");
        all!["items"]!.AsArray().Count.ShouldBe(1);
        all["items"]![0].Text("statement.period").ShouldBe("2026-11");
        var (_, other) = await _slice.GetAsync($"{Api}?producerCode={Uri.EscapeDataString(_producerCode)}&period=2026-10");
        other!["items"]!.AsArray().Count.ShouldBe(0);
        (await _slice.GetAsync($"{Api}?period=2026-13")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BO_BIL_15b_a_statement_is_frozen_once_the_finance_period_is_closed()
    {
        await using var closed = new BillingSlice(database, services =>
        {
            services.RemoveAll<IFinancePeriodService>();
            services.AddScoped<IFinancePeriodService, ClosedPeriods>();
        });
        await closed.SeedAsync();
        var producer = await NewProducerAsync(closed);
        var (policy, number) = await BilledAsync(closed);
        await ReportAsync(closed, producer, "AC-FREEZE-1", (number, policy.Total));

        var openId = Uri.EscapeDataString($"{producer}~2026-11~EUR");
        var (_, first) = await closed.GetAsync($"{Api}/{openId}");
        first.Text("statement.state").ShouldBe("FROZEN");
        var frozenId = first.Text("statement.statementId");
        Guid.TryParse(frozenId, out _).ShouldBeTrue();
        Amount(first!["statement"]!["collected"]).ShouldBe(policy.Total);

        // A later report in the same month does not change the stored statement, whichever way it is addressed.
        await ReportAsync(closed, producer, "AC-FREEZE-2", ("NO-SUCH-INVOICE", 11m));
        foreach (var id in new[] { frozenId, openId })
        {
            var (_, again) = await closed.GetAsync($"{Api}/{id}");
            again.Text("statement.statementId").ShouldBe(frozenId);
            again.Text("statement.itemCount").ShouldBe("1");
            Amount(again!["statement"]!["collected"]).ShouldBe(policy.Total);
        }

        (await closed.ScalarAsync<long>($"SELECT count(*) FROM bil.account_current WHERE producer_code = '{producer}'")).ShouldBe(1);
        (await closed.ScalarAsync<long>($"SELECT count(*) FROM bil.account_current_item WHERE statement_id = '{frozenId}'")).ShouldBe(1);
    }

    [Fact]
    public async Task BO_BIL_15b_a_dispute_holds_the_items_and_cannot_be_repeated()
    {
        var (policy, number) = await BilledAsync(_slice);
        await ReportAsync(_slice, _producerCode, "AC-DISPUTE", (number, policy.Total), ("NO-SUCH-INVOICE", 20m));
        var (_, statement) = await _slice.GetAsync($"{Api}/{Uri.EscapeDataString(OpenId)}");
        var items = statement!["items"]!.AsArray().Select(i => i!.Text("itemId")).ToList();

        var (unknown, unknownBody) = await _slice.PostAsync($"{Api}/dispute", new { statementId = OpenId, itemIds = new[] { Guid.NewGuid() }, reason = "x" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, unknownBody?.ToJsonString());
        unknownBody.Text("code").ShouldBe("BIL-ERR-ITEM-NOT-FOUND");

        var (ok, body) = await _slice.PostAsync($"{Api}/dispute", new { statementId = OpenId, itemIds = new[] { items[0] }, reason = "The amount is wrong" });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("dispute.state").ShouldBe("OPEN");
        body!["heldItems"]!.AsArray().Count.ShouldBe(1);

        var (_, after) = await _slice.GetAsync($"{Api}/{Uri.EscapeDataString(OpenId)}");
        after.Text("statement.disputedCount").ShouldBe("1");
        after!["items"]!.AsArray().Count(i => i!["disputed"]!.GetValue<bool>()).ShouldBe(1);

        var (again, conflict) = await _slice.PostAsync($"{Api}/dispute", new { statementId = OpenId, itemIds = new[] { items[0] }, reason = "again" });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict, conflict?.ToJsonString());
        conflict.Text("code").ShouldBe("BIL-ERR-ALREADY-DISPUTED");
        (await _slice.ScalarAsync<long>("SELECT count(*) FROM bil.account_current_dispute")).ShouldBe(1);
    }

    /// <summary>FIN with every period closed for posting.</summary>
    private sealed class ClosedPeriods : IFinancePeriodService
    {
        public Task<PeriodStatusResponse> StatusAsync(string legalEntity, ValidAt? validAt = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PeriodStatusResponse { LegalEntity = legalEntity, Period = "2026-11", State = "LOCKED", ClosedForPosting = true });
    }
}
