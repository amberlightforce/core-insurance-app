using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CoreIns.IntegrationTests.Platform;

/// <summary>BO-PLT-07: retention catalogue (periods stay Unverified), legal holds blocking erasure, erasure run counts, PLT subject operations.</summary>
public sealed class RetentionLegalHoldTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Admin = "Platform.Admin";

    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;

    public ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString);
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private static string Name(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, string user, object? body = null, string roles = Admin)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task BO_PLT_07_a_registered_dataset_has_no_period_and_a_schedule_change_needs_a_second_approver_and_stays_unverified()
    {
        var maker = Name("maker");
        var checker = Name("checker");
        var rc = Name("rc").ToUpperInvariant();
        var register = new { module = "BIL", recordClass = Name("ledger"), description = "Ledger entries", personalData = false, rcCode = rc, jurisdiction = "GR" };

        var (created, createdBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/register-dataset", maker, register);
        created.StatusCode.ShouldBe(HttpStatusCode.OK, createdBody?.ToJsonString());
        createdBody!["created"]!.GetValue<bool>().ShouldBeTrue();
        createdBody["dataset"]!["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");
        createdBody["dataset"]!["retentionPeriod"].ShouldBeNull();
        var (_, again) = await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/register-dataset", maker, register);
        again!["created"]!.GetValue<bool>().ShouldBeFalse();

        (await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/schedule", maker, new { rcCode = rc, jurisdiction = "GR", proposedPeriod = "ten years" }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var (read, readBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/schedule", maker, new { rcCode = rc, jurisdiction = "GR" });
        read.StatusCode.ShouldBe(HttpStatusCode.OK, readBody?.ToJsonString());
        readBody!["schedule"]!["datasets"]!.AsArray().Count.ShouldBe(1);
        readBody["schedule"]!["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");

        var change = new { rcCode = rc, jurisdiction = "GR", proposedPeriod = "P10Y", legalSource = "to be confirmed" };
        var (requested, requestedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/schedule", maker, change);
        requested.StatusCode.ShouldBe(HttpStatusCode.OK, requestedBody?.ToJsonString());
        var approvalId = requestedBody!["changeApprovalRequest"]!.GetValue<string>();
        requestedBody["schedule"]!["retentionPeriod"].ShouldBeNull();

        var withApproval = new { rcCode = rc, jurisdiction = "GR", proposedPeriod = "P10Y", legalSource = "to be confirmed", approvalRequestId = approvalId };
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/schedule", maker, withApproval)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var (_, approval) = await SendAsync(HttpMethod.Get, $"/api/plt/v1/approval/{approvalId}", checker);
        var hash = approval!["request"]!["payloadHash"]!.GetValue<string>();
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/approval/decide", maker, new { requestId = approvalId, decision = "Approve", payloadHash = hash }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/approval/decide", checker, new { requestId = approvalId, decision = "Approve", payloadHash = hash }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (applied, appliedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/schedule", maker, withApproval);
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, appliedBody?.ToJsonString());
        appliedBody!["schedule"]!["retentionPeriod"]!.GetValue<string>().ShouldBe("P10Y");
        appliedBody["schedule"]!["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");

        // A period with different content than the approved one is refused.
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/retention/schedule", maker, new { rcCode = rc, jurisdiction = "GR", proposedPeriod = "P1Y", approvalRequestId = approvalId }))
            .Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task BO_PLT_07_a_legal_hold_blocks_erasure_and_release_re_enables_it_and_runs_record_counts()
    {
        var officer = Name("officer");
        var party = PartyId.New().Value;
        var email = Name("subject") + "@example.test";
        var erase = new { partyId = party, caseId = Guid.NewGuid(), approvedBy = "dpo", knownIdentifiers = new Dictionary<string, string[]> { ["email"] = [email] } };

        // The subject has a directory entry (provisioned by its first call, then given the email).
        var oid = Name("subject-oid");
        (await SendAsync(HttpMethod.Get, "/api/plt/v1/user-profile/get-preferences", oid)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await ScalarAsync<long>($"WITH u AS (UPDATE plt.user_profile SET email = '{email}' WHERE entra_oid = '{oid}' RETURNING 1) SELECT count(*) FROM u");

        var (applied, appliedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/apply", officer, new { partyId = party, reason = "litigation", caseReference = "CASE-1" });
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, appliedBody?.ToJsonString());
        var holdId = appliedBody!["hold"]!["holdId"]!.GetValue<string>();

        var (check, checkBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/check", officer, new { partyId = party });
        check.StatusCode.ShouldBe(HttpStatusCode.OK, checkBody?.ToJsonString());
        checkBody!["held"]!.GetValue<bool>().ShouldBeTrue();
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/check", officer, new { })).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var (blocked, blockedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/erasure/execute", officer, erase);
        blocked.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, blockedBody?.ToJsonString());
        blockedBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-HELD");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.user_profile WHERE entra_oid = '{oid}'")).ShouldBe(1);

        // The module participants themselves also refuse to erase a held party (the decorator in front of every participant).
        var participant = _factory.Services.GetServices<IDsarParticipant>().Single(p => p.Module == "PLT");
        var subject = new SubjectRef(PartyId.From(party), new Dictionary<string, IReadOnlyList<string>> { ["email"] = [email] });
        var viaParticipant = await participant.EraseAsync(subject, new DsarContext(Guid.NewGuid(), "tester", "dpo"), TestContext.Current.CancellationToken);
        viaParticipant.Outcomes.ShouldAllBe(o => o.Kind == DsarOutcomeKind.Restricted && o.Detail!.StartsWith("NOT_ERASED", StringComparison.Ordinal));
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.user_profile WHERE entra_oid = '{oid}'")).ShouldBe(1);

        // Release re-enables erasure; the dry run calls nobody, the real run anonymises the user entry and records counts.
        var (released, releasedBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/release", officer, new { holdId, reason = "case closed" });
        released.StatusCode.ShouldBe(HttpStatusCode.OK, releasedBody?.ToJsonString());
        releasedBody!["hold"]!["status"]!.GetValue<string>().ShouldBe("Released");
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/release", officer, new { holdId, reason = "again" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/check", officer, new { partyId = party })).Body!["held"]!.GetValue<bool>().ShouldBeFalse();

        (await SendAsync(HttpMethod.Post, "/api/plt/v1/erasure/execute", officer, new { partyId = party, caseId = Guid.NewGuid(), approvedBy = officer }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (dry, dryBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/erasure/execute?dryRun=true", officer, erase);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK, dryBody?.ToJsonString());
        dryBody!["status"]!.GetValue<string>().ShouldBe("DryRun");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.user_profile WHERE entra_oid = '{oid}'")).ShouldBe(1);

        var (done, doneBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/erasure/execute", officer, erase);
        done.StatusCode.ShouldBe(HttpStatusCode.OK, doneBody?.ToJsonString());
        doneBody!["status"]!.GetValue<string>().ShouldBe("Completed");
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.user_profile WHERE entra_oid = '{oid}'")).ShouldBe(0);
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.user_profile WHERE entra_oid = 'erased:' || user_id::text AND display_name = 'Erased user' AND email IS NULL AND status = 'Disabled'"))
            .ShouldBeGreaterThanOrEqualTo(1);

        var runId = doneBody["runId"]!.GetValue<string>();
        var (runs, runsBody) = await SendAsync(HttpMethod.Get, "/api/plt/v1/retention/runs?limit=50", officer);
        runs.StatusCode.ShouldBe(HttpStatusCode.OK, runsBody?.ToJsonString());
        var items = runsBody!["items"]!.AsArray();
        var mine = items.Single(i => i!["runId"]!.GetValue<string>() == runId)!;
        mine["status"]!.GetValue<string>().ShouldBe("Completed");
        mine["anonymised"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        mine["restricted"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(0);
        mine["modules"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        items.Select(i => i!["status"]!.GetValue<string>()).ShouldContain("Held");
        items.Select(i => i!["status"]!.GetValue<string>()).ShouldContain("DryRun");
        (await SendAsync(HttpMethod.Get, "/api/plt/v1/retention/runs?status=Bogus", officer)).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BO_PLT_07_object_holds_subject_export_and_ror_template_validation()
    {
        var officer = Name("officer");
        var objectId = Guid.NewGuid().ToString("D");
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/apply", officer, new { objectType = "Claim", objectId, reason = "dispute" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/apply", officer, new { partyId = Guid.NewGuid(), objectType = "Claim", objectId, reason = "both" }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/check", officer, new { objectType = "Claim", objectId })).Body!["held"]!.GetValue<bool>().ShouldBeTrue();
        (await SendAsync(HttpMethod.Post, "/api/plt/v1/legal-holds/check", officer, new { objectType = "Claim", objectId = Guid.NewGuid().ToString("D") })).Body!["held"]!.GetValue<bool>().ShouldBeFalse();

        var (export, exportBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/subject/export", officer, new { partyId = Guid.NewGuid() }, "Staff.ComplianceOfficer");
        export.StatusCode.ShouldBe(HttpStatusCode.OK, exportBody?.ToJsonString());
        exportBody!["modules"]!.AsArray().Select(m => m!["module"]!.GetValue<string>()).ShouldContain("PLT");

        var (ror, rorBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/ror/export", officer, new { templateCode = "B_01.01" });
        ror.StatusCode.ShouldBe(HttpStatusCode.OK, rorBody?.ToJsonString());
        rorBody!["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");
        var (bad, badBody) = await SendAsync(HttpMethod.Post, "/api/plt/v1/ror/export", officer, new { templateCode = "nonsense" });
        bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badBody!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-TEMPLATE-INVALID");
    }
}
