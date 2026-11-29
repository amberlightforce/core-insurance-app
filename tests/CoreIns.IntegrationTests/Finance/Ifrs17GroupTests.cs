using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Party;
using CoreIns.IntegrationTests.Product;
using CoreIns.Modules.Reinsurance.Contracts.Events;
using CoreIns.SharedKernel.Identifiers;
using Npgsql;
using static CoreIns.IntegrationTests.Finance.FinanceSlice;

namespace CoreIns.IntegrationTests.Finance;

/// <summary>BO-FIN-14a: IFRS 17 groups at bind, stable assignment, documented correction, RI-held groups, movements and the group import.</summary>
public sealed class Ifrs17GroupTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string FinanceRole = "Staff.Finance";
    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;
    private FinanceSlice _slice = null!;
    private NpgsqlDataSource _db = null!;
    private string? _artefactHash;

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiHostFactory(database.AppConnectionString);
        _client = _factory.CreateClient();
        _slice = new FinanceSlice(_factory);
        _db = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        var (response, body) = await ProductApi.ImportAsync(_client, ProductApi.Seed("MOTOR-FIN"));
        response.IsSuccessStatusCode.ShouldBeTrue(body?.ToJsonString());
        _artefactHash = body.Text("artefactHash");
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body = null, string roles = FinanceRole, bool dryRun = false)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, "anna");
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (dryRun)
        {
            request.Headers.Add("X-Dry-Run", "true");
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<Policy> BoundAsync()
    {
        var policy = Policy.New($"POL{Random.Shared.Next(100_000_000, 999_999_999)}", "MOTOR-FIN", _artefactHash!);
        await _slice.PolicyBoundAsync(policy);
        await _slice.DrainAsync();
        return policy;
    }

    private Task<long> VersionsAsync(Guid subject) => ScalarAsync<long>(_db, $"SELECT count(*) FROM fin.ifrs17_assignment WHERE subject_id = '{subject}'");

    [Fact]
    public async Task A_bound_term_is_assigned_once_and_stays_in_its_group()
    {
        var policy = await BoundAsync();
        var (response, first) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/assignment?termId={policy.TermId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, first?.ToJsonString());
        first!["pending"]!.GetValue<bool>().ShouldBeFalse();
        first["portfolio"]!.GetValue<string>().ShouldBe("MOTOR-FIN");
        first["profitabilityGroup"]!.GetValue<string>().ShouldBe("NO_SIGNIFICANT_POSSIBILITY");
        first["model"]!.GetValue<string>().ShouldBe("PAA");
        first["version"]!.GetValue<int>().ShouldBe(1);
        first["groupCode"]!.GetValue<string>().ShouldBe($"MOTOR-FIN-{first["cohort"]!.GetValue<string>()}-NO_SIGNIFICANT_POSSIBILITY-PAA");

        // The same bind again (and a later event of the same term) changes nothing.
        await _slice.PolicyBoundAsync(policy);
        await _slice.DrainAsync();
        (await VersionsAsync(policy.TermId)).ShouldBe(1);
        var (_, again) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/assignment?termId={policy.TermId}");
        again!["groupId"]!.GetValue<string>().ShouldBe(first["groupId"]!.GetValue<string>());

        // A term FIN has not seen is pending, not an error; the group is in the registry with the term counted and an unverified legal status.
        var (_, pending) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/assignment?termId={Guid.CreateVersion7()}");
        pending!["pending"]!.GetValue<bool>().ShouldBeTrue();
        var (getResponse, group) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/{first["groupId"]!.GetValue<string>()}");
        getResponse.StatusCode.ShouldBe(HttpStatusCode.OK, group?.ToJsonString());
        group!["group"]!["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");
        group["group"]!["termCount"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        var (_, list) = await SendAsync(HttpMethod.Get, "/api/fin/v1/ifrs17-groups?filters=portfolio=MOTOR-FIN");
        list!["items"]!.AsArray().Any(i => i!["group"]!["groupId"]!.GetValue<string>() == first["groupId"]!.GetValue<string>()).ShouldBeTrue();
        (await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/assignment?termId={policy.TermId}", roles: "Staff.Underwriter")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_correction_reverses_the_version_and_appends_a_new_assignment()
    {
        var policy = await BoundAsync();
        var (_, before) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/assignment?termId={policy.TermId}");
        var cohort = before!["cohort"]!.GetValue<string>();
        var request = new
        {
            termId = policy.TermId, targetGroup = new { portfolio = "MOTOR-FIN", cohort, profitabilityGroup = "ONEROUS" }, reason = "Onerous at recognition", evidence = "Actuarial memo 2026-11",
        };

        var (dryResponse, dry) = await SendAsync(HttpMethod.Post, "/api/fin/v1/ifrs17-groups/correct-assignment", request, dryRun: true);
        dryResponse.StatusCode.ShouldBe(HttpStatusCode.OK, dry?.ToJsonString());
        dry!["dryRun"]!.GetValue<bool>().ShouldBeTrue();
        (await VersionsAsync(policy.TermId)).ShouldBe(1);

        var (response, body) = await SendAsync(HttpMethod.Post, "/api/fin/v1/ifrs17-groups/correct-assignment", request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["reversedVersion"]!.GetValue<int>().ShouldBe(1);
        body["newAssignmentVersion"]!.GetValue<int>().ShouldBe(3);
        (await VersionsAsync(policy.TermId)).ShouldBe(3);
        (await ScalarAsync<long>(_db, $"SELECT count(*) FROM fin.ifrs17_assignment WHERE subject_id = '{policy.TermId}' AND entry_kind = 'REVERSAL' AND version = 2")).ShouldBe(1);
        var (_, after) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/assignment?termId={policy.TermId}");
        after!["profitabilityGroup"]!.GetValue<string>().ShouldBe("ONEROUS");
        after["version"]!.GetValue<int>().ShouldBe(3);
        after["groupId"]!.GetValue<string>().ShouldNotBe(before["groupId"]!.GetValue<string>());

        // The same target again is refused; a missing reason or an unknown term is refused too.
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/ifrs17-groups/correct-assignment", request)).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/ifrs17-groups/correct-assignment", new { request.termId, request.targetGroup, reason = " ", request.evidence })).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/ifrs17-groups/correct-assignment", new { termId = Guid.CreateVersion7(), request.targetGroup, request.reason, request.evidence })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_activated_RI_contract_gets_its_own_held_group()
    {
        var sample = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.Root, "tests", "CoreIns.Contracts.Tests", "Generated", "Samples", "events", "ri.json")))!.AsArray()
            .First(e => e!["eventType"]!.GetValue<string>() == "RIContractActivated")!["payload"]!.DeepClone().AsObject();
        var contractId = Guid.CreateVersion7();
        sample["riContractId"] = contractId.ToString();
        sample["contractNumber"] = $"QS-{Random.Shared.Next(1000, 9999)}";
        sample["contractType"] = "QUOTA_SHARE";
        sample["year"] = 2026;
        await _slice.PublishAsync(RIContractActivatedV1.Descriptor, "RiContract", contractId.ToString(), sample, BusinessKeys.Empty.With("riContractId", contractId.ToString()));
        await _slice.DrainAsync();

        var (response, body) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/ri-held-assignment?riContractId={contractId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["pending"]!.GetValue<bool>().ShouldBeFalse();
        body["group"]!["kind"]!.GetValue<string>().ShouldBe("REINSURANCE_HELD");
        body["group"]!["portfolio"]!.GetValue<string>().ShouldStartWith("RI-QS-");
        (await VersionsAsync(contractId)).ShouldBe(1);
    }

    [Fact]
    public async Task Movements_roll_the_LRC_from_written_premium_to_earned_revenue()
    {
        var policy = await BoundAsync();
        await database.ExecuteAsSuperuserAsync(
            $"UPDATE fin.policy_context SET term_start = DATE '2026-11-01', term_end = DATE '2027-11-01' WHERE policy_term_id = '{policy.TermId}'", TestContext.Current.CancellationToken);
        var account = Guid.CreateVersion7();
        await _slice.EntryAsync(account, "WRITTEN", "2026-11-02",
            Line("LA-01", "DEBIT", "365.00", policy, account, "PREM-MTPL", "PREMIUM", "MTPL"), Line("LA-04", "CREDIT", "365.00", policy, account, "PREM-MTPL", "PREMIUM", "MTPL"));
        await _slice.DrainAsync();
        (await SendAsync(HttpMethod.Post, "/api/fin/v1/earning/run", new { asOf = "2026-11-30" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (_, group) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17-groups/assignment?termId={policy.TermId}");
        var code = group!["groupCode"]!.GetValue<string>();
        var (response, body) = await SendAsync(HttpMethod.Get, $"/api/fin/v1/ifrs17/movements?period=2026-11&groupPortfolio={code}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["legalStatus"]!.GetValue<string>().ShouldBe("Unverified");
        var lines = body["tables"]!.AsArray().Single()!["lrcExcludingLossComponent"]!.AsArray().ToDictionary(l => l!["code"]!.GetValue<string>(), l => decimal.Parse(l!["amount"]!["amount"]!.GetValue<string>(), CultureInfo.InvariantCulture));
        lines["PREMIUMS_WRITTEN"].ShouldBeGreaterThanOrEqualTo(365.00m);
        lines["INSURANCE_REVENUE"].ShouldBeLessThanOrEqualTo(-30.00m);
        lines["CLOSING"].ShouldBe(lines["OPENING"] + lines["PREMIUMS_WRITTEN"] + lines["PREMIUM_ADJUSTMENTS"] + lines["INSURANCE_REVENUE"]);
        (await SendAsync(HttpMethod.Get, "/api/fin/v1/ifrs17/movements")).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
