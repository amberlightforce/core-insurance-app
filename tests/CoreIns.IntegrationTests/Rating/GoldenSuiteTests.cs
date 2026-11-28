using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Rating.Services;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Rating;

/// <summary>
/// BO-RAT-07: golden suites (run, submit gate, rebaseline approval) over HTTP on a real PostgreSQL with the shiftable clock.
/// Maker <c>dev:maker</c> (Staff.UnderwritingManager) builds and submits; checker <c>dev:checker</c> (Platform.DesignAuthority) returns or schedules.
/// Every artefact is a product-version variant of the illustrative motor tariff (each test uses its own version), nothing here is a real tariff.
/// </summary>
public sealed class GoldenSuiteTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Maker = "dev:maker";
    private const string MakerRole = "Staff.UnderwritingManager";
    private const string Checker = "dev:checker";
    private const string CheckerRole = "Platform.DesignAuthority";
    private const string InboxRole = ",Staff.ClaimsManager"; // may use the approvals inbox (plt.Approval.decide); the authority comes from the other role
    private const string Product = "MOTOR-GR";
    private const string Today = "2026-11-02";

    private static readonly string[] NoSuchSuite = ["NO-SUCH-SUITE"];
    private static int _versionCounter = 100;

    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;
    private ShiftableClock _clock = null!;
    private string _baseHash = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { [ClockConfiguration.ModeKey] = "Shiftable" });
        _client = _factory.CreateClient();
        _clock = (ShiftableClock)_factory.Services.GetRequiredService<IClock>();
        _clock.Freeze(Instant.Parse(Today + "T09:00:00Z"));

        // The illustrative motor tariff is published lazily by the first rating call; publish it now and use it as the base artefact.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var transaction = await scope.ServiceProvider.GetRequiredService<DbSession>().BeginTransactionAsync(Ct);
            await scope.ServiceProvider.GetRequiredService<RatingStore>().EnsureSeededAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        _baseHash = (await ScalarAsync<string>("SELECT artefact_hash FROM rat.rating_artifact WHERE product_code = 'MOTOR-GR' AND product_version = '1.0'"))!;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private static string NewVersion() => "7." + Interlocked.Increment(ref _versionCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, string user, string roles, object? body = null)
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

        var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> PostAsync(string path, string user, string roles, object body) =>
        SendAsync(HttpMethod.Post, "/api/rat/v1/" + path, user, roles, body);

    private async Task<T?> ScalarAsync<T>(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        var value = await dataSource.CreateCommand(sql).ExecuteScalarAsync(Ct);
        return value is null or DBNull ? default : (T)value;
    }

    /// <summary>A change set for a fresh product version, built to an artefact: returns (version, artefact hash).</summary>
    private async Task<(string Version, string Hash)> BuildAsync(string? version = null, string dataStatus = "ILLUSTRATIVE_TEST_DATA", object? tableHashes = null)
    {
        version ??= NewVersion();
        var (created, change) = await PostAsync("rating-change-sets", Maker, MakerRole, new { productCode = Product, productVersion = version, baseArtefactHash = _baseHash, tableHashes, reason = "Test change" });
        created.StatusCode.ShouldBe(HttpStatusCode.OK, change?.ToJsonString());
        var (built, body) = await PostAsync("rating-artifacts/build", Maker, MakerRole, new { changeSetId = change.Text("changeSetId"), dataStatus });
        built.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("artefactStatus").ShouldBe("DRAFT");
        return (version, body.Text("artefactHash"));
    }

    private async Task<string> LifecycleAsync(string hash)
    {
        var (response, body) = await SendAsync(HttpMethod.Get, $"/api/rat/v1/rating-artifacts/{hash}", Maker, MakerRole);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body.Text("status.lifecycle");
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> SubmitAsync(string hash) =>
        PostAsync("rating-artifacts/submit", Maker, MakerRole, new { artefactHash = hash, reason = "Ready for review" });

    private Task<(HttpResponseMessage Response, JsonNode? Body)> UnusedScheduleAsync(string hash, string? effectiveFrom = null, string user = Checker, string roles = CheckerRole) =>
        PostAsync("rating-artifacts/schedule", user, roles, new { artefactHash = hash, effectiveFrom, reason = "Approved" });

    private async Task ExecAsync(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await dataSource.CreateCommand(sql).ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task The_seeded_cases_pass_on_the_illustrative_tariff_and_the_result_has_the_pack_certify_shape()
    {
        var (response, body) = await PostAsync("golden-suites/run", Maker, MakerRole, new { artefactHash = _baseHash });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("outcome").ShouldBe("PASSED");
        var suite = body!["results"]!.AsArray().Single()!;
        suite.Text("suite").ShouldBe("MOTOR-GR-CORE");
        suite["total"]!.GetValue<int>().ShouldBe(6);
        suite["passed"]!.GetValue<int>().ShouldBe(6);
        suite["failedCases"]!.AsArray().Count.ShouldBe(0);
        body["cases"]!.AsArray().Select(c => c!.Text("caseCode")).ShouldContain("MINIMUM-OWN-DAMAGE");
        (await ScalarAsync<string>($"SELECT outcome FROM rat.golden_run WHERE run_id = '{body.Text("runId")}'")).ShouldBe("PASSED");

        var (_, filtered) = await PostAsync("golden-suites/run", Maker, MakerRole, new { artefactHash = _baseHash, suites = NoSuchSuite });
        filtered.Text("outcome").ShouldBe("FAILED"); // nothing ran: not a pass
        filtered!["cases"]!.AsArray().Count.ShouldBe(0);
    }

    [Fact]
    public async Task An_unknown_artefact_is_refused()
    {
        var (response, _) = await PostAsync("golden-suites/run", Maker, MakerRole, new { artefactHash = new string('e', 64) });

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_failing_case_blocks_submit_and_the_expected_value_changes_only_through_an_approved_rebaseline()
    {
        var (version, hash) = await BuildAsync();
        // A tariff change that the golden values do not know: the expected MTPL premium of one case no longer matches.
        await ExecAsync("UPDATE rat.golden_case SET expected_premium = 999.00 WHERE case_code = 'BASE-MTPL'");

        var (_, run) = await PostAsync("golden-suites/run", Maker, MakerRole, new { artefactHash = hash });
        run.Text("outcome").ShouldBe("FAILED");
        run!["results"]!.AsArray().Single()!["failedCases"]!.AsArray().Select(c => c!.GetValue<string>()).ShouldBe(["BASE-MTPL"]);

        var (blocked, problem) = await SubmitAsync(hash);
        blocked.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        problem!.ToJsonString().ShouldContain("EVIDENCE-INCOMPLETE");
        (await LifecycleAsync(hash)).ShouldBe("DRAFT");

        // The proposal carries the current and the proposed value and opens a PLT approval; nothing changes yet.
        var (requested, proposal) = await PostAsync("golden-suites/request-rebaseline", Maker, MakerRole, new { artefactHash = hash, reason = "Tariff update 2027" });
        requested.StatusCode.ShouldBe(HttpStatusCode.OK, proposal?.ToJsonString());
        proposal.Text("status").ShouldBe("PENDING");
        var change = proposal!["results"]!.AsArray().Single()!;
        change.Text("expectedPremium").ShouldBe("999.00");
        change.Text("actualPremium").ShouldBe("121.50");
        (await ScalarAsync<decimal>("SELECT expected_premium FROM rat.golden_case WHERE case_code = 'BASE-MTPL'")).ShouldBe(999.00m);

        // The maker cannot decide it; the checker can, through the approvals inbox.
        var payloadHash = (await ScalarAsync<string>($"SELECT payload_hash FROM rat.golden_rebaseline WHERE rebaseline_id = '{proposal.Text("rebaselineId")}'"))!.Trim();
        var (self, _) = await SendAsync(HttpMethod.Post, "/api/plt/v1/approval/decide", Maker, MakerRole + InboxRole, new { requestId = proposal.Text("approvalRequestId"), decision = "Approve", payloadHash });
        self.IsSuccessStatusCode.ShouldBeFalse();
        var (_, stillFailing) = await PostAsync("golden-suites/run", Maker, MakerRole, new { artefactHash = hash });
        stillFailing.Text("outcome").ShouldBe("FAILED");

        var (decided, decision) = await SendAsync(HttpMethod.Post, "/api/plt/v1/approval/decide", Checker, CheckerRole + InboxRole, new { requestId = proposal.Text("approvalRequestId"), decision = "Approve", payloadHash });
        decided.StatusCode.ShouldBe(HttpStatusCode.OK, decision?.ToJsonString());

        var (_, after) = await PostAsync("golden-suites/run", Maker, MakerRole, new { artefactHash = hash });
        after.Text("outcome").ShouldBe("PASSED");
        (await ScalarAsync<decimal>("SELECT expected_premium FROM rat.golden_case WHERE case_code = 'BASE-MTPL'")).ShouldBe(121.50m);
        (await ScalarAsync<int>("SELECT baseline_version FROM rat.golden_case WHERE case_code = 'BASE-MTPL'")).ShouldBe(2);
        (await ScalarAsync<string>($"SELECT status FROM rat.golden_rebaseline WHERE rebaseline_id = '{proposal.Text("rebaselineId")}'")).ShouldBe("APPLIED");

        var (submitted, _) = await SubmitAsync(hash);
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK);
        version.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_rebaseline_of_a_passing_suite_is_refused()
    {
        var (response, _) = await PostAsync("golden-suites/request-rebaseline", Maker, MakerRole, new { artefactHash = _baseHash, reason = "No change" });

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }
}
