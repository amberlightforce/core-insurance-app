using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>BO-CMP-11: taxonomy import and activation (four eyes, two versions in parallel), validation and in-house XBRL rendering against a TEST taxonomy.</summary>
public sealed class TaxonomyTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Officer = "Staff.ComplianceOfficer";
    private const string Root = "/api/cmp/v1";

    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> Call(HttpMethod method, string path, string user, object? body = null, bool dryRun = false, string roles = Officer)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(Root + path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(body);
        }

        if (dryRun)
        {
            request.Headers.Add("X-Dry-Run", "true");
        }

        var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private static string Package(string code, bool extraRequired = true) => JsonSerializer.Serialize(new
    {
        code,
        name = "Test taxonomy (illustrative, not a regulatory taxonomy)",
        @namespace = "urn:coreins:test-taxonomy:" + code.ToLowerInvariant(),
        prefix = "tt",
        dataPoints = new object[]
        {
            new { code = "T.R0010", concept = "GrossWrittenPremium", type = "monetary", required = true },
            new { code = "T.R0020", concept = "PolicyCount", type = "integer", required = extraRequired },
            new { code = "T.R0030", concept = "Comment", type = "string", required = false },
        },
    });

    private async Task<(string Code, string Period)> ImportedAndActive(string version = "1.0", string? code = null, string? period = null)
    {
        code ??= "TEST-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        period ??= "P" + Guid.NewGuid().ToString("N")[..8];
        var (imported, body) = await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code), version, referencePeriods = new[] { period } });
        imported.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var (activated, active) = await Call(HttpMethod.Post, "/taxonomies/activate", "checker", new { packageCode = code, version });
        activated.StatusCode.ShouldBe(HttpStatusCode.OK, active?.ToJsonString());
        active.Text("taxonomyVersion.status").ShouldBe("ACTIVE");
        return (code, period);
    }

    private async Task<string> Submission(string period)
    {
        var (created, body) = await Call(HttpMethod.Post, "/submissions", "maker", new { submissionType = "TEST_XBRL", regulator = "BOG", periodLabel = period, periodFrom = "2026-01-01", periodTo = "2026-12-31" });
        created.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body.Text("submission.submissionId");
    }

    [Fact]
    public async Task A_package_is_imported_unverified_then_activated_by_a_second_user_and_a_second_version_runs_in_parallel()
    {
        var code = "TEST-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var p1 = "P" + Guid.NewGuid().ToString("N")[..8];
        var p2 = "P" + Guid.NewGuid().ToString("N")[..8];
        var (_, dry) = await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code), version = "1.0", referencePeriods = new[] { p1 } }, dryRun: true);
        dry.Text("taxonomyVersion.status").ShouldBe("IMPORTED");
        dry!["taxonomyVersion"]!["archiveId"].ShouldBeNull();

        var (imported, one) = await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code), version = "1.0", referencePeriods = new[] { p1 } });
        imported.StatusCode.ShouldBe(HttpStatusCode.OK, one?.ToJsonString());
        one.Text("taxonomyVersion.legalStatus").ShouldBe("Unverified");
        one.Text("taxonomyVersion.status").ShouldBe("IMPORTED");
        one.Text("taxonomyVersion.dataPointCount").ShouldBe("3");
        one!["taxonomyVersion"]!["archiveId"]!.GetValue<string>().ShouldNotBeNullOrEmpty();

        var (again, same) = await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code), version = "1.0", referencePeriods = new[] { p1 } });
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        same.Text("taxonomyVersion.taxonomyId").ShouldBe(one.Text("taxonomyVersion.taxonomyId"));
        var (clash, clashBody) = await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code, extraRequired: false), version = "1.0", referencePeriods = new[] { p1 } });
        clash.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        clashBody.Text("code").ShouldBe("CMP-ERR-TAXONOMY-EXISTS");

        var (self, selfBody) = await Call(HttpMethod.Post, "/taxonomies/activate", "importer", new { packageCode = code, version = "1.0" });
        self.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        selfBody.Text("code").ShouldBe("CMP-ERR-APPROVAL-SAME-USER");
        var (ok, active) = await Call(HttpMethod.Post, "/taxonomies/activate", "checker", new { packageCode = code, version = "1.0" });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, active?.ToJsonString());
        active.Text("taxonomyVersion.status").ShouldBe("ACTIVE");
        active.Text("taxonomyVersion.activatedBy").ShouldBe("checker");

        // Version 2.0 for a later period is active beside 1.0; one that shares a period is refused.
        await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code), version = "2.0", referencePeriods = new[] { p2 } });
        (await Call(HttpMethod.Post, "/taxonomies/activate", "checker", new { packageCode = code, version = "2.0" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code), version = "3.0", referencePeriods = new[] { p2 } });
        var (overlap, overlapBody) = await Call(HttpMethod.Post, "/taxonomies/activate", "checker", new { packageCode = code, version = "3.0" });
        overlap.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        overlapBody.Text("code").ShouldBe("CMP-ERR-TAXONOMY-PERIOD-OVERLAP");

        var (_, list) = await Call(HttpMethod.Get, "/taxonomies?limit=200", "checker");
        list!["items"]!.AsArray().Count(i => i!["packageCode"]!.GetValue<string>() == code).ShouldBe(3);

        (await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = "not json", version = "9", referencePeriods = new[] { p1 } })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await Call(HttpMethod.Post, "/taxonomies/import", "importer", new { package = Package(code), version = "9", referencePeriods = new[] { p1 } }, roles: "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Facts_are_validated_and_rendered_to_a_stored_instance_with_a_hash()
    {
        var (_, period) = await ImportedAndActive();
        var id = await Submission(period);
        var facts = new object[]
        {
            new { dataPoint = "T.R0010", value = "1250.50", unit = "EUR" },
            new { dataPoint = "T.R0020", value = "42" },
            new { dataPoint = "T.R0030", value = "a < b & c" },
        };

        var (validated, report) = await Call(HttpMethod.Post, "/submissions/validate-taxonomy", "maker", new { submissionId = id, facts });
        validated.StatusCode.ShouldBe(HttpStatusCode.OK, report?.ToJsonString());
        report!["validationReport"]!["valid"]!.GetValue<bool>().ShouldBeTrue();
        report.Text("validationReport.legalStatus").ShouldBe("Unverified");
        report["validationReport"]!["issues"]!.AsArray().Any(i => i!["code"]!.GetValue<string>() == "TAXONOMY-ILLUSTRATIVE").ShouldBeTrue();

        var (dry, dryBody) = await Call(HttpMethod.Post, "/submissions/render-xbrl", "maker", new { submissionId = id, facts }, dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        dryBody!["instanceReference"].ShouldBeNull();
        var dryHash = dryBody.Text("instanceHash");
        dryHash.Length.ShouldBe(64);

        var (rendered, body) = await Call(HttpMethod.Post, "/submissions/render-xbrl", "maker", new { submissionId = id, facts });
        rendered.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("instanceHash").ShouldBe(dryHash);
        Guid.TryParse(body.Text("instanceReference"), out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Unmapped_data_points_missing_values_and_unknown_periods_fail_closed()
    {
        var (code, period) = await ImportedAndActive();
        var id = await Submission(period);

        var (unmapped, unmappedBody) = await Call(HttpMethod.Post, "/submissions/render-xbrl", "maker", new { submissionId = id, facts = new object[] { new { dataPoint = "T.NOPE", value = "1" } } });
        unmapped.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unmappedBody.Text("code").ShouldBe("CMP-ERR-DATAPOINT-UNMAPPED");

        var bad = new object[] { new { dataPoint = "T.R0010", value = "12.345" } };
        var (validated, report) = await Call(HttpMethod.Post, "/submissions/validate-taxonomy", "maker", new { submissionId = id, packageCode = code, facts = bad });
        validated.StatusCode.ShouldBe(HttpStatusCode.OK, report?.ToJsonString());
        report!["validationReport"]!["valid"]!.GetValue<bool>().ShouldBeFalse();
        var codes = report["validationReport"]!["issues"]!.AsArray().Select(i => i!["code"]!.GetValue<string>()).ToList();
        codes.ShouldContain("BAD-VALUE");
        codes.ShouldContain("MISSING-REQUIRED");

        var (render, renderBody) = await Call(HttpMethod.Post, "/submissions/render-xbrl", "maker", new { submissionId = id, facts = bad });
        render.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        renderBody.Text("code").ShouldBe("CMP-ERR-VALIDATION-BLOCKING");

        var other = await Submission("NOPE" + Guid.NewGuid().ToString("N")[..8]);
        var (unknown, unknownBody) = await Call(HttpMethod.Post, "/submissions/validate-taxonomy", "maker", new { submissionId = other, facts = Array.Empty<object>() });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknownBody.Text("code").ShouldBe("CMP-ERR-TAXONOMY-UNKNOWN");

        var (missing, _) = await Call(HttpMethod.Post, "/submissions/validate-taxonomy", "maker", new { submissionId = Guid.NewGuid(), facts = Array.Empty<object>() });
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
