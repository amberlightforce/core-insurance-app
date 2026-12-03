using System.Net;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Finance;

/// <summary>BO-FIN-16: <c>fin.Dsar.export/restrict</c> over HTTP. Ledger records are statutory: restrict keeps them and adds one restriction row.</summary>
public sealed class FinanceDsarRouteTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Admin = "Platform.Admin";
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<long> CountAsync(string sql, Guid party)
    {
        await using var source = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("p", party);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Posts one balanced journal whose first line names <paramref name="party"/> as counterparty (raw SQL: the module posts these from events).</summary>
    private async Task SeedLedgerAsync(Guid party, string amount)
    {
        var journal = Guid.CreateVersion7();
        var number = "JNL2026" + Random.Shared.NextInt64(9_000_000_000, 9_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await database.ExecuteAsSuperuserAsync(
            $"""
            BEGIN;
            INSERT INTO fin.financial_period (period_id, legal_entity_id, period_code, status, created_at) VALUES (gen_random_uuid(), '{ApiHostFactory.LegalEntityId}', '2026-11', 'OPEN', now()) ON CONFLICT (legal_entity_id, period_code) DO NOTHING;
            INSERT INTO fin.journal_entry (journal_id, journal_number, legal_entity_id, legal_entity_code, jurisdiction, book, accounting_date, business_date,
                period_id, source_type, source_module, source_event_type, source_event_ids, source_ref, rule_set_id, rule_set_version, rule_codes,
                functional_currency, correlation_id, posted_at, posted_by)
            VALUES ('{journal}', '{number}', '{ApiHostFactory.LegalEntityId}', 'GR-TEST', 'GR', 'IFRS17', DATE '2026-11-03', DATE '2026-11-03',
                (SELECT period_id FROM fin.financial_period WHERE legal_entity_id = '{ApiHostFactory.LegalEntityId}' AND period_code = '2026-11'), 'EVENT', 'BIL', 'BillingEntryPosted', ARRAY[]::uuid[], 'dsar-fin-16',
                (SELECT rule_set_id FROM fin.posting_rule_set WHERE version_no = 1), 1, ARRAY['RAW'], 'EUR', 'x', now(), 'test');
            INSERT INTO fin.journal_line (line_id, journal_id, line_no, legal_entity_id, book, account_code, side, amount, currency, amount_functional,
                functional_currency, rule_code, business_date, counterparty_party_id)
            VALUES (gen_random_uuid(), '{journal}', 1, '{ApiHostFactory.LegalEntityId}', 'IFRS17', 'GL-1110', 'DEBIT', {amount}, 'EUR', {amount}, 'EUR', 'RAW', DATE '2026-11-03', '{party}'),
                   (gen_random_uuid(), '{journal}', 2, '{ApiHostFactory.LegalEntityId}', 'IFRS17', 'GL-1210', 'CREDIT', {amount}, 'EUR', {amount}, 'EUR', 'RAW', DATE '2026-11-03', NULL);
            COMMIT;
            """, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Export_returns_only_the_subjects_lines_and_writes_nothing()
    {
        using var client = _factory.CreateClient();
        var subject = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await SeedLedgerAsync(subject, "11.11");
        await SeedLedgerAsync(other, "22.22");

        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/fin/v1/dsar/export", new { partyId = subject }, roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("module").ShouldBe("FIN");
        body.Text("outcomes.0.recordCount").ShouldBe("1");
        var payload = body.Text("exportPayload");
        payload.ShouldContain("11.11");
        payload.ShouldContain(subject.ToString());
        payload.ShouldNotContain("22.22");
        payload.ShouldNotContain(other.ToString());
        (await CountAsync("SELECT count(*) FROM fin.dsar_restriction WHERE subject_party_id = @p", subject)).ShouldBe(0);
    }

    [Fact]
    public async Task Restrict_keeps_the_ledger_and_is_idempotent_and_the_export_afterwards_still_reports_the_class()
    {
        using var client = _factory.CreateClient();
        var subject = Guid.CreateVersion7();
        await SeedLedgerAsync(subject, "33.33");

        for (var i = 0; i < 2; i++)
        {
            var (restricted, body) = await SendAsync(client, HttpMethod.Post, "/api/fin/v1/dsar/restrict",
                new { partyId = subject, scope = new { reason = "OBJECTION", retentionEnd = "2035-12-31" } }, roles: Admin);
            restricted.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
            body.Text("outcomes.0.kind").ShouldBe("Restricted");
            body.Text("outcomes.0.retentionEnd").ShouldBe("2035-12-31");
        }

        // Statutory ledger: the lines stay, and the second call does not add a second restriction row.
        (await CountAsync("SELECT count(*) FROM fin.journal_line WHERE counterparty_party_id = @p", subject)).ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM fin.dsar_restriction WHERE subject_party_id = @p", subject)).ShouldBe(1);

        var (exported, export) = await SendAsync(client, HttpMethod.Post, "/api/fin/v1/dsar/export", new { partyId = subject }, roles: Admin);
        exported.StatusCode.ShouldBe(HttpStatusCode.OK, export?.ToJsonString());
        export.Text("outcomes.0.kind").ShouldBe("Restricted");
        export.Text("exportPayload").ShouldContain("33.33");
    }

    [Fact]
    public async Task A_party_without_ledger_records_is_not_held_and_bad_calls_are_refused()
    {
        using var client = _factory.CreateClient();
        var unknown = Guid.CreateVersion7();
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/fin/v1/dsar/restrict", new { partyId = unknown }, roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcomes.0.kind").ShouldBe("NotHeld");
        (await CountAsync("SELECT count(*) FROM fin.dsar_restriction WHERE subject_party_id = @p", unknown)).ShouldBe(0);

        (await SendAsync(client, HttpMethod.Post, "/api/fin/v1/dsar/restrict", new { partyId = Guid.Empty }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(client, HttpMethod.Post, "/api/fin/v1/dsar/export", new { partyId = unknown }, roles: "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(client, HttpMethod.Post, "/api/fin/v1/dsar/restrict", new { partyId = unknown }, roles: "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
