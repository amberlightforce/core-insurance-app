using System.Net;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Bil;

/// <summary>
/// BO-BIL-18: <c>bil.Import.reverse</c>, <c>bil.Import.convertCurrency</c> and <c>bil.Dsar.*</c> over REST. Reversal removes only the untouched
/// batch, is refused whole after collection and is idempotent; the conversion is a report; the DSAR routes are admin only and restrict (never
/// destroy) the regulated records. Amounts are illustrative.
/// </summary>
public sealed class ImportDsarRouteTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Admin = "Platform.Admin";
    private const string Migration = "Staff.MigrationManager";
    private BillingSlice _slice = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slice = new BillingSlice(database);
        await _slice.SeedAsync();
    }

    public async ValueTask DisposeAsync() => await _slice.DisposeAsync();

    private async Task ExecuteAsync(string sql)
    {
        await using var command = _slice.DataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<(string Account, string Entity, string Party)> AccountAsync()
    {
        var policy = await _slice.BindAsync();
        await _slice.DrainAsync();
        var invoice = await _slice.InvoiceOfAsync(policy.PolicyId);
        var account = invoice.Text("invoice.billingAccountId");
        var entity = await _slice.ScalarAsync<string>($"SELECT legal_entity_id::text FROM bil.billing_account WHERE billing_account_id = '{account}'");
        return (account, entity, policy.PartyId);
    }

    private Task SeedReceivableAsync(string account, string entity, string party, Guid batch, string number, decimal collected = 0m) =>
        ExecuteAsync(
            $"INSERT INTO bil.migration_receivable (receivable_id, legal_entity_id, batch_id, legacy_invoice_number, billing_account_id, payer_party_id, original_amount, outstanding_amount, collected_amount, currency, due_date, origin, imported_at, imported_by) " +
            $"VALUES (gen_random_uuid(), '{entity}', '{batch}', '{number}', '{account}', '{party}', 100.00, 100.00, {collected.ToString(System.Globalization.CultureInfo.InvariantCulture)}, 'USD', '2026-01-31', 'MIGRATION', now(), 'test')");

    [Fact]
    public async Task Reverse_removes_the_untouched_batch_once_is_idempotent_and_needs_the_migration_role()
    {
        var (account, entity, party) = await AccountAsync();
        var batch = Guid.NewGuid();
        var number = $"INV-{Guid.NewGuid():N}";
        await SeedReceivableAsync(account, entity, party, batch, number);

        var (denied, _) = await _slice.PostAsync("/api/bil/v1/import/reverse", new { batchId = batch });
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (dry, dryBody) = await _slice.PostAsync("/api/bil/v1/import/reverse?dryRun=true", new { batchId = batch }, Migration);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.migration_receivable WHERE legacy_invoice_number = '{number}'")).ShouldBe(1);

        var (first, body) = await _slice.PostAsync("/api/bil/v1/import/reverse", new { batchId = batch }, Migration);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.migration_receivable WHERE legacy_invoice_number = '{number}'")).ShouldBe(0);

        var (second, again) = await _slice.PostAsync("/api/bil/v1/import/reverse", new { batchId = batch }, Migration);
        second.StatusCode.ShouldBe(HttpStatusCode.OK, again?.ToJsonString());
        again!["reversalReportPerObject"]!["reversed"]!.GetValue<int>().ShouldBe(0);

        var (missing, _) = await _slice.PostAsync("/api/bil/v1/import/reverse", new { }, Migration);
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Reverse_is_refused_whole_when_cash_was_collected()
    {
        var (account, entity, party) = await AccountAsync();
        var batch = Guid.NewGuid();
        var number = $"INV-{Guid.NewGuid():N}";
        await SeedReceivableAsync(account, entity, party, batch, number, collected: 40m);

        var (response, body) = await _slice.PostAsync("/api/bil/v1/import/reverse", new { batchId = batch }, Migration);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body?.ToJsonString());
        body.Text("code").ShouldBe("BIL-ERR-LIVE-ACTIVITY", body?.ToJsonString());
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.migration_receivable WHERE legacy_invoice_number = '{number}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Convert_currency_reports_the_plan_at_the_migration_rate_and_changes_nothing()
    {
        var (account, entity, party) = await AccountAsync();
        var batch = Guid.NewGuid();
        await SeedReceivableAsync(account, entity, party, batch, $"INV-{Guid.NewGuid():N}");

        var (response, body) = await _slice.PostAsync(
            "/api/bil/v1/import/convert-currency", new { fromCurrency = "USD", toCurrency = "EUR", rate = "0.915", batchId = batch }, Migration);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["conversionReport"]!["lineCount"]!.GetValue<int>().ShouldBe(1);
        body["conversionReport"]!["totalAfter"]!.GetValue<decimal>().ShouldBe(91.50m);
        body["conversionReport"]!["applied"]!.GetValue<bool>().ShouldBeFalse();

        var (bad, _) = await _slice.PostAsync("/api/bil/v1/import/convert-currency", new { fromCurrency = "USD", toCurrency = "USD", rate = "1" }, Migration);
        bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Dsar_routes_are_admin_only_export_restrict_and_erase_never_destroy_the_records()
    {
        var (account, _, party) = await AccountAsync();

        var (denied, _) = await _slice.PostAsync("/api/bil/v1/dsar/export", new { partyId = party }, Migration);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (exported, export) = await _slice.PostAsync("/api/bil/v1/dsar/export", new { partyId = party }, Admin);
        exported.StatusCode.ShouldBe(HttpStatusCode.OK, export?.ToJsonString());
        export!["export"]!["module"]!.GetValue<string>().ShouldBe("BIL");

        var (restricted, restrict) = await _slice.PostAsync("/api/bil/v1/dsar/restrict", new { partyId = party, scope = new { reason = "OBJECTION" } }, Admin);
        restricted.StatusCode.ShouldBe(HttpStatusCode.OK, restrict?.ToJsonString());
        var rows = await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.dsar_restriction WHERE subject_party_id = '{party}'");
        rows.ShouldBeGreaterThan(0);

        var (erased, erase) = await _slice.PostAsync("/api/bil/v1/dsar/erase", new { partyId = party, dsarId = Guid.NewGuid() }, Admin);
        erased.StatusCode.ShouldBe(HttpStatusCode.OK, erase?.ToJsonString());
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.billing_account WHERE billing_account_id = '{account}'")).ShouldBe(1);
        (await _slice.ScalarAsync<long>($"SELECT count(*) FROM bil.dsar_restriction WHERE subject_party_id = '{party}'")).ShouldBe(rows);

        var (invalid, _) = await _slice.PostAsync("/api/bil/v1/dsar/erase", new { }, Admin);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
