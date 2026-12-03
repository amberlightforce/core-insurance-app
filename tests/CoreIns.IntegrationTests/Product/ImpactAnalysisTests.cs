using System.Net;
using System.Text.Json.Nodes;
using CoreIns.IntegrationTests.Party;
using CoreIns.Modules.Policy.Contracts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Product.ProductApi;

namespace CoreIns.IntegrationTests.Product;

/// <summary>BO-PFC-08: the read-only impact analysis over HTTP, with a stubbed POL reader and with the real (empty) POL query.</summary>
public sealed class ImpactAnalysisTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private const string Author = "Platform.ReleaseManager";

    private sealed class StubPolicyVersions(Func<string, IReadOnlyList<string>, IReadOnlyDictionary<string, ProductVersionUsage>> answer) : IPolicyProductVersionQuery
    {
        public List<(string Product, string[] Versions)> Calls { get; } = [];

        public Task<IReadOnlyDictionary<string, ProductVersionUsage>> CountAsync(string productCode, IReadOnlyList<string> versions, CancellationToken cancellationToken = default)
        {
            Calls.Add((productCode, [.. versions]));
            return Task.FromResult(answer(productCode, versions));
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> CreateChangeSetAsync(HttpClient client, string code)
    {
        (await ImportAsync(client, Seed(code))).Response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var (response, body) = await PartyApi.SendAsync(client, HttpMethod.Post, "/api/pfc/v1/change-sets", new { productCode = code, baseVersion = "1.0" }, Author);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        return body.Text("changeSetState.changeSetId");
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> RunAsync(HttpClient client, object id, string roles = Author) =>
        PartyApi.SendAsync(client, HttpMethod.Post, "/api/pfc/v1/impact-analysises/run", new { changeSetId = id }, roles);

    [Fact]
    public async Task counts_per_version_come_from_the_stubbed_pol_reader_and_the_base_version_gives_the_totals()
    {
        var stub = new StubPolicyVersions((_, versions) => versions.ToDictionary(v => v, v => v == "1.0" ? new ProductVersionUsage(7, 3) : new ProductVersionUsage(1, 0)));
        await using var factory = new ApiHostFactory(database.AppConnectionString).WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IPolicyProductVersionQuery>(stub)));
        using var client = factory.CreateClient();
        var id = await CreateChangeSetAsync(client, "MOTOR-IA1");

        var (response, body) = await RunAsync(client, id);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, body?.ToJsonString());
        body.Text("status").ShouldBe("COMPLETED");
        body.Text("productCode").ShouldBe("MOTOR-IA1");
        body.Text("baseVersion").ShouldBe("1.0");
        body.Text("totalPolicies").ShouldBe("7");
        body.Text("totalQuotes").ShouldBe("3");
        body.Text("ratingImpactAvailable").ShouldBe("false");
        body.Text("versions.0.version").ShouldBe("1.0");
        body.Text("versions.0.isBase").ShouldBe("true");
        stub.Calls.Count.ShouldBe(1);
        stub.Calls[0].Product.ShouldBe("MOTOR-IA1");
        stub.Calls[0].Versions.ShouldBe(["1.0"]);
    }

    [Fact]
    public async Task an_unknown_change_set_is_404_and_a_caller_without_the_role_is_403()
    {
        await using var factory = new ApiHostFactory(database.AppConnectionString).WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton<IPolicyProductVersionQuery>(new StubPolicyVersions((_, _) => new Dictionary<string, ProductVersionUsage>()))));
        using var client = factory.CreateClient();
        var (missing, missingBody) = await RunAsync(client, Guid.NewGuid());
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missingBody.Text("code").ShouldBe("PFC-ERR-CHANGE-SET-NOT-FOUND");

        var (forbidden, _) = await RunAsync(client, Guid.NewGuid(), roles: "Staff.Billing");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task a_pol_failure_is_503_data_unavailable()
    {
        await using var factory = new ApiHostFactory(database.AppConnectionString).WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton<IPolicyProductVersionQuery>(new StubPolicyVersions((_, _) => throw new InvalidOperationException("pol down")))));
        using var client = factory.CreateClient();
        var id = await CreateChangeSetAsync(client, "MOTOR-IA2");
        var (response, body) = await RunAsync(client, id);
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        body.Text("code").ShouldBe("PFC-ERR-DATA-UNAVAILABLE");
    }

    [Fact]
    public async Task the_real_pol_query_answers_zero_counts_for_a_product_nothing_is_pinned_to()
    {
        await using var factory = new ApiHostFactory(database.AppConnectionString);
        using var client = factory.CreateClient();
        var id = await CreateChangeSetAsync(client, "MOTOR-IA3");
        var (response, body) = await RunAsync(client, id);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, body?.ToJsonString());
        body.Text("totalPolicies").ShouldBe("0");
        body.Text("totalQuotes").ShouldBe("0");
        body.Text("versions.0.policies").ShouldBe("0");
    }
}
