using System.Net;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>BO-CMP-12: CMP legacy import endpoints (service actor only), rerun idempotency by legacy id, malformed rows, dry run; evidence and traceability export.</summary>
public sealed class ImportEndpointTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Migration = "Staff.MigrationManager";
    private const string Officer = "Staff.ComplianceOfficer";
    private const string Root = "/api/cmp/v1";

    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public void Dispose() => _factory.Dispose();

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> PostAsync(string path, object body, string roles = Migration, bool dryRun = false)
    {
        using var client = _factory.CreateClient();
        return await SendAsync(client, HttpMethod.Post, Root + path + (dryRun ? "?dryRun=true" : string.Empty), body, roles: roles);
    }

    private static string Legacy() => "L-" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task Imports_are_for_the_migration_actor_only()
    {
        foreach (var path in new[] { "/complaints/import", "/dsar/import", "/clocks/import", "/fiscal-documents/import" })
        {
            var (response, _) = await PostAsync(path, new { legacyRecords = new[] { new { legacyId = Legacy() } } }, Officer);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
        }
    }

    [Fact]
    public async Task A_complaint_import_rerun_creates_nothing_new_and_a_malformed_row_does_not_stop_the_batch()
    {
        var good = Legacy();
        var body = new
        {
            legacyRecords = new object[]
            {
                new { legacyId = good, description = "Legacy complaint about a late claim", receivedAt = "2026-01-05T09:00:00Z", channel = "EMAIL", complainantType = "INDIVIDUAL" },
                new { legacyId = Legacy(), description = "" },
                new { description = "no legacy id" },
                new { legacyId = Legacy(), description = "bad type", complainantType = "MARTIAN" },
            },
        };
        var (first, one) = await PostAsync("/complaints/import", body);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        one.Text("outcomes.0.outcome").ShouldBe("IMPORTED");
        one.Text("outcomes.1.outcome").ShouldBe("INVALID");
        one.Text("outcomes.2.outcome").ShouldBe("INVALID");
        one.Text("outcomes.3.outcome").ShouldBe("INVALID");
        var coreId = one.Text("outcomes.0.coreId");

        var (second, two) = await PostAsync("/complaints/import", body);
        second.StatusCode.ShouldBe(HttpStatusCode.OK, two?.ToJsonString());
        two.Text("outcomes.0.outcome").ShouldBe("ALREADY_IMPORTED");
        two.Text("outcomes.0.coreId").ShouldBe(coreId);

        // The imported complaint is a normal complaint.
        using var client = _factory.CreateClient();
        var (got, complaint) = await SendAsync(client, HttpMethod.Get, $"{Root}/complaints/{coreId}", null, roles: Officer);
        got.StatusCode.ShouldBe(HttpStatusCode.OK, complaint?.ToJsonString());
    }

    [Fact]
    public async Task A_dry_run_import_reports_but_stores_nothing()
    {
        var legacy = Legacy();
        var body = new { legacyRecords = new[] { new { legacyId = legacy, subjectPartyId = Guid.CreateVersion7(), requestType = "ACCESS" } } };
        var (dry, dryBody) = await PostAsync("/dsar/import", body, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        dryBody.Text("outcomes.0.outcome").ShouldBe("IMPORTED");

        var (real, realBody) = await PostAsync("/dsar/import", body);
        real.StatusCode.ShouldBe(HttpStatusCode.OK, realBody?.ToJsonString());
        realBody.Text("outcomes.0.outcome").ShouldBe("IMPORTED");

        var (again, againBody) = await PostAsync("/dsar/import", body);
        again.StatusCode.ShouldBe(HttpStatusCode.OK, againBody?.ToJsonString());
        againBody.Text("outcomes.0.outcome").ShouldBe("ALREADY_IMPORTED");
        againBody.Text("outcomes.0.coreId").ShouldBe(realBody.Text("outcomes.0.coreId"));
    }

    [Fact]
    public async Task A_dsar_import_rejects_a_row_without_a_known_request_type()
    {
        var (response, body) = await PostAsync("/dsar/import", new { legacyRecords = new[] { new { legacyId = Legacy(), subjectPartyId = Guid.CreateVersion7(), requestType = "TELEPORT" } } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcomes.0.outcome").ShouldBe("INVALID");
    }

    [Fact]
    public async Task A_clock_import_is_idempotent_uses_hand_over_dates_and_reports_bad_rows()
    {
        var subject = new { module = "BIL", type = "DelinquencyCase", id = Guid.CreateVersion7().ToString() };
        var body = new
        {
            legacyRecords = new object[]
            {
                new { clockCode = "BIL_NONPAY_NOTICE", subjectRef = subject, startedAt = "2026-11-01T08:00:00Z" },
                new { clockCode = "BIL_NONPAY_NOTICE", subjectRef = new { module = "BIL", type = "DelinquencyCase", id = Guid.CreateVersion7().ToString() } },
                new { clockCode = "NO_SUCH_CLOCK", subjectRef = subject, startedAt = "2026-11-01T08:00:00Z" },
            },
        };
        var (first, one) = await PostAsync("/clocks/import", body);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        one.Text("outcomes.0.outcome").ShouldBe("IMPORTED");
        one.Text("outcomes.1.outcome").ShouldBe("FAILED");
        one.Text("outcomes.2.outcome").ShouldBe("FAILED");
        var id = one.Text("outcomes.0.coreId");

        var (_, two) = await PostAsync("/clocks/import", body);
        two.Text("outcomes.0.coreId").ShouldBe(id);

        // handOverDates supplies the start of a record without startedAt (keyed by the subject id).
        var other = Guid.CreateVersion7().ToString();
        var (handed, three) = await PostAsync(
            "/clocks/import",
            new
            {
                legacyRecords = new[] { new { clockCode = "BIL_NONPAY_NOTICE", subjectRef = new { module = "BIL", type = "DelinquencyCase", id = other } } },
                handOverDates = new Dictionary<string, string> { [other] = "2026-11-02" },
            });
        handed.StatusCode.ShouldBe(HttpStatusCode.OK, three?.ToJsonString());
        three.Text("outcomes.0.outcome").ShouldBe("IMPORTED");
    }

    [Fact]
    public async Task A_fiscal_document_import_stores_a_registered_legacy_document_once_and_rejects_incomplete_rows()
    {
        var legacy = Legacy();
        var record = new
        {
            legacyId = legacy, sourceType = "INVOICE", sourceId = Guid.NewGuid().ToString(), issueDate = "2025-06-30", counterpartyPartyId = Guid.CreateVersion7(), total = 123.45m, currency = "EUR",
            series = "LEG-" + Guid.NewGuid().ToString("N")[..6], number = "1", mark = "400" + Random.Shared.NextInt64(100000000, 999999999), uid = Guid.NewGuid().ToString("N"),
        };
        var body = new { legacyRecords = new object[] { record, new { legacyId = Legacy(), sourceType = "INVOICE" } } };
        var (first, one) = await PostAsync("/fiscal-documents/import", body);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        one.Text("outcomes.0.outcome").ShouldBe("IMPORTED");
        one.Text("outcomes.1.outcome").ShouldBe("INVALID");

        var (_, two) = await PostAsync("/fiscal-documents/import", body);
        two.Text("outcomes.0.outcome").ShouldBe("ALREADY_IMPORTED");
        two.Text("outcomes.0.coreId").ShouldBe(one.Text("outcomes.0.coreId"));

        // Same series and number under another legacy id: refused, not a duplicate fiscal number.
        var (_, three) = await PostAsync("/fiscal-documents/import", new { legacyRecords = new[] { new { record.sourceType, sourceId = "other", record.issueDate, record.counterpartyPartyId, record.total, record.currency, record.series, record.number, record.mark, record.uid, legacyId = Legacy() } } });
        three.Text("outcomes.0.outcome").ShouldBe("FAILED");
    }

    [Fact]
    public async Task An_empty_or_oversized_batch_is_rejected()
    {
        var (empty, _) = await PostAsync("/complaints/import", new { legacyRecords = Array.Empty<object>() });
        empty.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var many = Enumerable.Range(0, 201).Select(_ => new { legacyId = Legacy(), description = "x" }).ToArray();
        var (big, body) = await PostAsync("/complaints/import", new { legacyRecords = many });
        big.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        body.Text("code").ShouldBe("CMP-ERR-BULK-LIMIT");
    }

    [Fact]
    public async Task Evidence_is_stored_once_and_the_traceability_export_lists_requirement_control_evidence_as_csv()
    {
        var requirement = "REQ-CMP-" + Random.Shared.Next(1000, 9999);
        var control = "CTL-" + Guid.NewGuid().ToString("N")[..6];
        var evidence = new { requirementId = requirement, controlId = control, title = "=cmd|' /C calc'!A0", evidenceType = "attestation", contentRef = "doc:" + Guid.NewGuid().ToString("N") };
        var (submitted, one) = await PostAsync("/evidence/submit", new { records = new object[] { evidence } }, Officer);
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        one.Text("createdCount").ShouldBe("1");
        one.Text("records.0.evidenceType").ShouldBe("ATTESTATION");

        var (_, again) = await PostAsync("/evidence/submit", new { records = new object[] { evidence } }, Officer);
        again.Text("createdCount").ShouldBe("0");
        again.Text("records.0.evidenceId").ShouldBe(one.Text("records.0.evidenceId"));

        var (exported, csv) = await PostAsync("/traceability/export", new { requirementIds = new[] { requirement } }, Officer);
        exported.StatusCode.ShouldBe(HttpStatusCode.OK, csv?.ToJsonString());
        csv.Text("file.rowCount").ShouldBe("1");
        var content = csv.Text("file.content");
        content.ShouldStartWith("requirementId,controlId,evidenceId,");
        content.ShouldContain(requirement + "," + control);
        content.ShouldContain(",'=cmd|"); // formula guarded
        csv.Text("records.0.controlId").ShouldBe(control);
    }

    [Fact]
    public async Task Evidence_with_an_unknown_requirement_form_is_refused_and_needs_the_compliance_role()
    {
        var (bad, body) = await PostAsync("/evidence/submit", new { records = new object[] { new { requirementId = "nonsense", controlId = "C1", title = "t", evidenceType = "DOCUMENT" } } }, Officer);
        bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        body.Text("code").ShouldBe("CMP-ERR-REQ-UNKNOWN");

        var (denied, _) = await PostAsync("/evidence/submit", new { records = new object[] { new { requirementId = "REQ-CMP-006", controlId = "C1", title = "t", evidenceType = "DOCUMENT" } } }, Migration);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
