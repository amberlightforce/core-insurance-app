using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Data.Persistence;
using CoreIns.Modules.Data.Services.Actuarial;
using CoreIns.SharedKernel;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Data;

/// <summary>BO-DAT-09: actuarial supply to FIN (input set, run, result set, supersede) and SCR results intake.</summary>
public sealed class DataActuarialTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private readonly ApiHostFactory _factory = new(database.AppConnectionString);

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<JsonNode?> SendAsync(string path, object? body, string user, HttpStatusCode expected, HttpMethod? method = null)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, "Platform.Admin");
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        if (request.Method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(expected, text);
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    private static string Csv(params string[] lines) => "dataPoint,value\n" + string.Join('\n', lines);

    private const string Complete = "SCR,1000.00\nMCR,250.00\nBSCR,900.00\nOPERATIONAL_RISK,100.00\nELIGIBLE_OWN_FUNDS_SCR,1500.00\nELIGIBLE_OWN_FUNDS_MCR,1400.00";

    private static object ScrBody(string file, string period = "2026-Q3") =>
        new { entity = "GR-TEST", period, resultFile = file.StartsWith("dataPoint", StringComparison.Ordinal) ? file : Csv(file), preparerAttestation = "Approved by the risk function" };

    [Fact]
    public void Completeness_check_finds_missing_invalid_duplicate_and_unknown_points()
    {
        var (points, findings) = ScrResults.Check(Csv("SCR,10.005", "MCR,5", "MCR,6", "FOO,1", "BSCR,-1"));
        points.Select(p => p.DataPoint).ShouldBe(["MCR", "FOO"]);
        findings.Select(f => (f.DataPoint, f.Code.ToString())).ShouldContain(("SCR", "InvalidValue"));
        findings.Select(f => (f.DataPoint, f.Code.ToString())).ShouldContain(("BSCR", "InvalidValue"));
        findings.Select(f => (f.DataPoint, f.Code.ToString())).ShouldContain(("MCR", "Duplicate"));
        findings.Select(f => (f.DataPoint, f.Code.ToString())).ShouldContain(("FOO", "UnknownDataPoint"));
        findings.Select(f => (f.DataPoint, f.Code.ToString())).ShouldContain(("OPERATIONAL_RISK", "Missing"));
        ScrResults.Check("nonsense").Findings.ShouldHaveSingleItem().Code.ToString().ShouldBe("BadLine");
    }

    [Fact]
    public async Task Complete_scr_results_are_accepted_by_a_second_person_only()
    {
        var submitted = await SendAsync("/api/dat/v1/scr-results/submit", ScrBody(Complete), "preparer", HttpStatusCode.OK);
        submitted.Text("status").ShouldBe("SUBMITTED");
        var id = submitted.Text("resultSetId");

        await SendAsync("/api/dat/v1/scr-results/accept", new { resultSetId = id }, "preparer", HttpStatusCode.UnprocessableEntity);
        var accepted = await SendAsync("/api/dat/v1/scr-results/accept", new { resultSetId = id, comment = "ok" }, "acceptor", HttpStatusCode.OK);
        accepted.Text("status").ShouldBe("ACCEPTED");
        await SendAsync("/api/dat/v1/scr-results/accept", new { resultSetId = id }, "other", HttpStatusCode.Conflict);

        var read = await SendAsync($"/api/dat/v1/scr-results/{id}", null, "acceptor", HttpStatusCode.OK, HttpMethod.Get);
        read.Text("status").ShouldBe("ACCEPTED");
        read.Text("legalStatus").ShouldBe("Unverified");
        read!["dataPoints"]!.AsArray().Count.ShouldBe(6);
    }

    [Fact]
    public async Task Incomplete_scr_results_are_stored_with_findings_and_cannot_be_accepted()
    {
        var submitted = await SendAsync("/api/dat/v1/scr-results/submit", ScrBody(Csv("SCR,1000.00", "MCR,250.00")), "preparer", HttpStatusCode.OK);
        submitted.Text("status").ShouldBe("INCOMPLETE");
        submitted!["completenessFindings"]!.AsArray().Count.ShouldBeGreaterThanOrEqualTo(4);
        await SendAsync("/api/dat/v1/scr-results/accept", new { resultSetId = submitted.Text("resultSetId") }, "acceptor", HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Scr_submit_refuses_a_foreign_entity_and_a_bad_period()
    {
        await SendAsync("/api/dat/v1/scr-results/submit", new { entity = "OTHER", period = "2026", resultFile = Csv(Complete), preparerAttestation = "x" }, "preparer", HttpStatusCode.BadRequest);
        await SendAsync("/api/dat/v1/scr-results/submit", ScrBody(Complete, "Q3-2026"), "preparer", HttpStatusCode.BadRequest);
        await SendAsync($"/api/dat/v1/scr-results/{Guid.NewGuid()}", null, "preparer", HttpStatusCode.NotFound, HttpMethod.Get);
    }

    private async Task<string> ActivateModelAsync(string status = "ACTIVE")
    {
        var feature = $"IBNR-{Guid.NewGuid():N}";
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DataDbContext>();
        db.Models.Add(new ModelRow { ModelId = Guid.CreateVersion7(), FeatureKey = feature, Version = "1", Status = status, CreatedAt = Instant.Parse("2026-10-01T00:00:00Z") });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return $"{feature}@1";
    }

    [Fact]
    public async Task Input_set_needs_an_active_model_and_reconciles_with_fin()
    {
        var draft = await ActivateModelAsync("DRAFT");
        await SendAsync("/api/dat/v1/actuarial/input-set", new { valuationDate = "2026-09-30", modelVersion = draft, attestation = "complete" }, "actuary", HttpStatusCode.UnprocessableEntity);
        await SendAsync("/api/dat/v1/actuarial/input-set", new { valuationDate = "2026-09-30", modelVersion = "nonsense", attestation = "complete" }, "actuary", HttpStatusCode.BadRequest);

        var model = await ActivateModelAsync();
        var set = await SendAsync("/api/dat/v1/actuarial/input-set", new { valuationDate = "2026-09-30", modelVersion = model, attestation = "complete" }, "actuary", HttpStatusCode.OK);
        set.Text("status").ShouldBe("READY");
        set.Text("finAck.extractId").ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Run_is_unique_per_valuation_date_until_superseded_and_results_go_to_fin()
    {
        var model = await ActivateModelAsync();
        var date = "2026-08-31";
        var set = await SendAsync("/api/dat/v1/actuarial/input-set", new { valuationDate = date, modelVersion = model, attestation = "complete" }, "actuary", HttpStatusCode.OK);
        var setId = set.Text("inputSetId");

        var run = await SendAsync("/api/dat/v1/actuarial/run", new { inputSetId = setId, attestation = "as extracted" }, "actuary", HttpStatusCode.OK);
        run.Text("status").ShouldBe("OPEN");
        var runId = run.Text("runId");
        await SendAsync("/api/dat/v1/actuarial/run", new { inputSetId = setId, attestation = "again" }, "actuary", HttpStatusCode.Conflict);

        // FIN decides whether the (empty-ledger) result set is valid; either way DAT hands it over and records FIN's answer.
        var result = await SendAsync("/api/dat/v1/actuarial-result-sets/submit", new
        {
            runId, ibnrTotal = "10.00", licAdjustmentTotal = "0.00", lrcBalance = "0.00", licBalance = "0.00", attestation = "signed",
            lines = new[] { new { measure = "IBNR", groupCode = "G1", amount = "10.00" } },
        }, "actuary", HttpStatusCode.OK);
        result.Text("finAck.resultSetId").ShouldNotBeNullOrEmpty();
        var status = result.Text("status");
        status.ShouldBeOneOf("RESULT_INVALID", "RESULT_SUBMITTED");

        // A set FIN holds for approval blocks both a resubmission and a supersede; an INVALID one does not.
        var expected = status == "RESULT_SUBMITTED" ? HttpStatusCode.Conflict : HttpStatusCode.OK;
        await SendAsync("/api/dat/v1/actuarial/supersede", new { runId, reason = "new model parameters" }, "actuary", expected);
        if (expected == HttpStatusCode.OK)
        {
            var next = await SendAsync("/api/dat/v1/actuarial/run", new { inputSetId = setId, attestation = "second run" }, "actuary", HttpStatusCode.OK);
            next.Text("runId").ShouldNotBe(runId);
        }

        await SendAsync("/api/dat/v1/actuarial/supersede", new { runId = Guid.NewGuid(), reason = "x" }, "actuary", HttpStatusCode.NotFound);
    }
}
