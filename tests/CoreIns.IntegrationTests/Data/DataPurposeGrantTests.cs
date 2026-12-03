using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Data.Commands;
using CoreIns.Modules.Data.Services;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using static CoreIns.IntegrationTests.Data.DataGrantApi;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Data;

/// <summary>BO-DAT-07: purpose grants (second-person approval, fail-closed reads) and erasure / restriction reaching the conformed layer.</summary>
public sealed class DataPurposeGrantTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Entity = "GR-TEST";
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private static EventEnvelope Envelope(ModuleCode producer, string eventType, string aggregateType, Guid policyId, JsonObject payload, string occurred, string product) => new()
    {
        EventId = EventId.New(),
        EventType = EventTypeName.Parse(eventType),
        SchemaVersion = "1.0",
        Producer = producer,
        AggregateType = aggregateType,
        AggregateId = policyId.ToString(),
        AggregateSequence = 1,
        OccurredAt = Instant.Parse(occurred),
        RecordedAt = Instant.Parse(occurred),
        LegalEntity = LegalEntityCode.Parse(Entity),
        Jurisdiction = Jurisdiction.Parse("GR"),
        ConfigurationHash = ConfigurationHash.Parse(new string('a', 64)),
        BusinessKeys = BusinessKeys.Empty.With("policyId", policyId.ToString()).With("productCode", product),
        CorrelationId = CorrelationId.New(),
        Actor = ActorRef.User("user-1"),
        Origin = EventOrigin.Live,
        DataClassification = DataClassification.P0,
        Payload = payload,
    };

    private static JsonObject Money(string amount) => new() { ["amount"] = amount, ["currency"] = "EUR" };

    private async Task IngestAsync(EventEnvelope envelope)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EventIngestion>().IngestAsync(envelope, TestContext.Current.CancellationToken);
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private async Task LinkAsync(string subject, string kind, Guid id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ConformedSubjectData>().LinkAsync(subject, Entity, kind, id, TestContext.Current.CancellationToken);
    }

    private static string NewReader() => "reader-" + Guid.NewGuid().ToString("N")[..8];

    private sealed record Seeded(string Product, Guid Policy, Guid Term, Guid Invoice, EventEnvelope Issued, EventEnvelope Billed);

    /// <summary>One policy with one 120.00 premium invoice, linked to a fresh subject token.</summary>
    private async Task<(Seeded Data, string Subject)> SeedAsync()
    {
        var product = $"MOTOR-{Guid.NewGuid():N}";
        var policy = Guid.NewGuid();
        var term = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        var issued = Envelope(ModuleCode.POL, "PolicyIssued", "Policy", policy, new JsonObject { ["termId"] = term, ["transactionId"] = Guid.NewGuid(), ["issuedAt"] = "2026-01-01T00:00:00Z", ["documentIds"] = new JsonArray(), ["riskPostcodeArea"] = "GR10" }, "2026-01-01T00:00:00Z", product);
        var billed = Envelope(ModuleCode.BIL, "InvoiceIssued", "BillingAccount", policy, new JsonObject
        {
            ["invoiceId"] = invoice,
            ["kind"] = "INVOICE",
            ["termIds"] = new JsonArray(term.ToString()),
            ["totalsByCategory"] = new JsonArray(new JsonObject { ["category"] = "PREMIUM", ["amount"] = Money("120.00") }),
        }, "2026-10-05T00:00:00Z", product);
        await IngestAsync(issued);
        await IngestAsync(billed);
        var subject = "sub-" + Guid.NewGuid().ToString("N");
        await LinkAsync(subject, "POLICY", policy);
        await LinkAsync(subject, "INVOICE", invoice);
        return (new Seeded(product, policy, term, invoice, issued, billed), subject);
    }

    private async Task<JsonNode?> RunMartAsync(string product) =>
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/marts/run", new { mart = "PORTFOLIO_PREMIUM", period = "2026", productCode = product, validAt = "2026-12-31" }, user: "maker", expected: HttpStatusCode.Accepted);

    private static string TracePath(JsonNode? run, string product, string? purpose) =>
        $"/api/dat/v1/lineage/trace?{(purpose is null ? string.Empty : $"purpose={purpose}&")}runId={run.Text("runId")}&figureKey={Uri.EscapeDataString($"GWP|{product}|2026-10|")}";

    // ---- purpose grants ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_mart_read_of_source_rows_needs_an_active_grant_and_fails_closed_without_one()
    {
        var (data, _) = await SeedAsync();
        var run = await RunMartAsync(data.Product);
        var who = NewReader();
        var reader = Key(who);

        // No purpose, an unknown purpose, and a purpose without a grant are all refused.
        var noPurpose = await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, null), user: who, expected: HttpStatusCode.Forbidden);
        noPurpose.Text("code").ShouldBe("DAT-ERR-062");
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "WHATEVER"), user: who, expected: HttpStatusCode.Forbidden);
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: who, expected: HttpStatusCode.Forbidden);

        // A requested (not yet approved) grant gives nothing.
        var id = await GrantAsync(_factory, reader, "AUDIT", "rpt_conformed.fact_premium", ["row_id", "source_event_id", "amount"], approve: false);
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: who, expected: HttpStatusCode.Forbidden);

        // Approved, but the ledger columns (aggregate ids) are not covered yet: still refused.
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = id, decision = "APPROVE" }, user: Checker);
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: who, expected: HttpStatusCode.Forbidden);

        await GrantAsync(_factory, reader, "AUDIT", "rpt_raw.event_ledger", ["event_id", "aggregate_id"]);
        var trace = await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: who);
        trace!["sourceRecordsRef"]!["rows"]!.AsArray().Count.ShouldBe(1);

        // The grant is bound to the grantee and to the purpose.
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: "someone-else", expected: HttpStatusCode.Forbidden);
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "REGULATORY_REPORTING"), user: who, expected: HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_second_person_decides_and_revoking_or_expiring_ends_the_access()
    {
        var (data, _) = await SeedAsync();
        var run = await RunMartAsync(data.Product);
        var grantee = "grantee-" + Guid.NewGuid().ToString("N")[..8];

        var premium = await GrantAsync(_factory, Key(grantee), "AUDIT", "rpt_conformed.fact_premium", ["row_id", "source_event_id", "amount"], approve: false);
        await GrantAsync(_factory, Key(grantee), "AUDIT", "rpt_raw.event_ledger", ["event_id", "aggregate_id"]);

        // The requester and the grantee cannot decide; a missing grant is 404; a decided grant cannot be decided again.
        (await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = premium, decision = "APPROVE" }, user: Maker, expected: HttpStatusCode.UnprocessableContent)).Text("code").ShouldBe("DAT-ERR-063");
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = premium, decision = "APPROVE" }, user: grantee, expected: HttpStatusCode.UnprocessableContent);
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = Guid.NewGuid(), decision = "APPROVE" }, user: Checker, expected: HttpStatusCode.NotFound);
        var approved = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = premium, decision = "APPROVE", note = "ok" }, user: Checker);
        approved!["grant"]!.Text("status").ShouldBe("ACTIVE");
        approved["grant"]!.Text("decidedBy").ShouldBe(Key(Checker));
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = premium, decision = "REJECT" }, user: Checker, expected: HttpStatusCode.Conflict);
        (await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: grantee)).ShouldNotBeNull();

        // Expiry: the same grant, once past its end, gives nothing.
        await ScalarAsync($"UPDATE dat.purpose_grant SET expires_at = now() - interval '1 minute' WHERE grant_id = '{premium}'");
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: grantee, expected: HttpStatusCode.Forbidden);

        // Revoke: a reason is required, only an active grant can be revoked, and access ends at once.
        var again = await GrantAsync(_factory, Key(grantee), "AUDIT", "rpt_conformed.fact_premium", ["row_id", "source_event_id", "amount"]);
        (await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: grantee)).ShouldNotBeNull();
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/revoke", new { grantId = again, reason = " " }, user: Checker, expected: HttpStatusCode.BadRequest);
        var revoked = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/revoke", new { grantId = again, reason = "No longer needed" }, user: Checker);
        revoked!["grant"]!.Text("status").ShouldBe("REVOKED");
        await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: grantee, expected: HttpStatusCode.Forbidden);
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/revoke", new { grantId = again, reason = "twice" }, user: Checker, expected: HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_request_is_checked_against_the_catalogue_and_the_expiry_window()
    {
        var grantee = Key("someone");
        var good = new { purpose = "AUDIT", dataSet = "rpt_conformed.fact_premium", columns = new[] { "amount", "invoice_id" }, grantee, expiry = Expiry(30) };
        var ok = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good, user: Maker);
        ok!["grant"]!.Text("status").ShouldBe("REQUESTED");
        ok["grant"]!["columns"]!.AsArray().Select(c => c!.ToString()).ShouldBe(["amount", "invoice_id"]);

        // Identifier columns are not allowed for an actuarial purpose (DAT-ERR-061); nor are unknown data sets or columns.
        (await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good with { purpose = "ACTUARIAL_ANALYSIS" }, user: Maker, expected: HttpStatusCode.UnprocessableContent)).Text("code").ShouldBe("DAT-ERR-061");
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good with { columns = ["no_such_column"] }, user: Maker, expected: HttpStatusCode.UnprocessableContent);
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good with { dataSet = "dat.subject_key" }, user: Maker, expected: HttpStatusCode.UnprocessableContent);

        // Expiry must be in the future and within a year; the grantee must be an actor key.
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good with { expiry = Expiry(-1) }, user: Maker, expected: HttpStatusCode.BadRequest);
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good with { expiry = Expiry(400) }, user: Maker, expected: HttpStatusCode.BadRequest);
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good with { grantee = "plain-name" }, user: Maker, expected: HttpStatusCode.BadRequest);

        // Roles: billing staff can neither request nor decide.
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", good, roles: "Staff.Billing", expected: HttpStatusCode.Forbidden);
        await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = Guid.NewGuid(), decision = "APPROVE" }, roles: "Staff.Billing", expected: HttpStatusCode.Forbidden);
    }

    // ---- erasure and restriction on the conformed layer --------------------------------------------------------------------

    [Fact]
    public async Task Erasure_anonymises_the_conformed_rows_and_a_mart_re_run_no_longer_leads_to_the_subject()
    {
        var (data, subject) = await SeedAsync();
        var who = NewReader();
        await GrantTraceAsync(_factory, Key(who));
        var before = await RunMartAsync(data.Product);
        var gwp = await ScalarAsync($"SELECT value FROM rpt_mart.mart_figure WHERE run_id = '{before.Text("runId")}' AND figure_key = 'GWP|{data.Product}|2026-10|'");
        gwp.ShouldNotBeNull();
        var traced = await SendAsync(_factory, HttpMethod.Get, TracePath(before, data.Product, "AUDIT"), user: who);
        traced!["sourceRecordsRef"]!["rawEvents"]![0]!.Text("aggregateId").ShouldBe(data.Policy.ToString());

        var exported = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/subject/export", new { requestId = "x", subjectToken = subject });
        exported.Text("conformedRowCount").ShouldBe("2");

        var erased = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/erasure/execute", new { requestId = "req-" + Guid.NewGuid().ToString("N"), subjectToken = subject });
        erased.Text("status").ShouldBe("ERASED");
        erased.Text("conformedRowCount").ShouldBe("2");

        // No conformed row carries the policy, term or invoice id any more; the postcode area is gone; the ledger events are scrubbed.
        (await ScalarAsync($"SELECT count(*) FROM rpt_conformed.fact_policy_term WHERE policy_id = '{data.Policy}' OR term_id = '{data.Term}'")).ShouldBe(0L);
        (await ScalarAsync($"SELECT count(*) FROM rpt_conformed.fact_premium WHERE invoice_id = '{data.Invoice}' OR term_id = '{data.Term}'")).ShouldBe(0L);
        (await ScalarAsync($"SELECT count(*) FROM rpt_conformed.fact_policy_term WHERE product_code = '{data.Product}' AND postcode_area IS NOT NULL")).ShouldBe(0L);
        (await ScalarAsync($"SELECT count(*) FROM rpt_raw.event_ledger WHERE aggregate_id = '{data.Policy}' OR envelope::text LIKE '%{data.Invoice}%'")).ShouldBe(0L);
        (await ScalarAsync($"SELECT count(*) FROM rpt_raw.event_ledger WHERE event_id = '{data.Billed.EventId}' AND (envelope->>'erased') = 'true'")).ShouldBe(1L);

        // A re-run keeps the premium (financial reporting) but its lineage no longer shows the subject's ids.
        var after = await RunMartAsync(data.Product);
        var gwpAfter = await ScalarAsync($"SELECT value FROM rpt_mart.mart_figure WHERE run_id = '{after.Text("runId")}' AND figure_key = 'GWP|{data.Product}|2026-10|'");
        gwpAfter.ShouldBe(gwp);
        var retraced = await SendAsync(_factory, HttpMethod.Get, TracePath(after, data.Product, "AUDIT"), user: who);
        retraced!.ToJsonString().ShouldNotContain(data.Policy.ToString());
        retraced.ToJsonString().ShouldNotContain(data.Invoice.ToString());

        // The subject no longer exports anything, here or on the conformed layer.
        var gone = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/subject/export", new { requestId = "x", subjectToken = subject });
        gone.Text("status").ShouldBe("ERASED");
        (await ScalarAsync($"SELECT count(*) FROM dat.subject_link WHERE subject_token = '{subject}' AND anonymised_at IS NOT NULL")).ShouldBe(2L);
    }

    [Fact]
    public async Task Restriction_hides_the_rows_from_row_level_reads_and_blocks_erasure()
    {
        var (data, subject) = await SeedAsync();
        var who = NewReader();
        await GrantTraceAsync(_factory, Key(who));
        var run = await RunMartAsync(data.Product);
        (await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: who))!["sourceRecordsRef"]!["rows"]!.AsArray().Count.ShouldBe(1);

        var restricted = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/restriction/apply", new { requestId = "r-" + Guid.NewGuid().ToString("N"), subjectToken = subject });
        restricted.Text("status").ShouldBe("RESTRICTED");
        restricted.Text("conformedRowCount").ShouldBe("2");

        // The rows stay (counted, unchanged) but are not listed.
        var trace = await SendAsync(_factory, HttpMethod.Get, TracePath(run, data.Product, "AUDIT"), user: who);
        trace!["sourceRecordsRef"]!["rows"]!.AsArray().Count.ShouldBe(0);
        trace["sourceRecordsRef"]!.Text("sourceCount").ShouldBe("1");
        (await ScalarAsync($"SELECT count(*) FROM rpt_conformed.fact_policy_term WHERE policy_id = '{data.Policy}'")).ShouldBe(1L);

        // Erasure is refused while the restriction stands (DAT-ERR-060) and nothing is anonymised.
        var refused = await SendAsync(_factory, HttpMethod.Post, "/api/dat/v1/erasure/execute", new { requestId = "e-" + Guid.NewGuid().ToString("N"), subjectToken = subject }, expected: HttpStatusCode.UnprocessableContent);
        refused.Text("code").ShouldBe("DAT-ERR-060");
        (await ScalarAsync($"SELECT count(*) FROM rpt_conformed.fact_policy_term WHERE policy_id = '{data.Policy}'")).ShouldBe(1L);
    }
}
