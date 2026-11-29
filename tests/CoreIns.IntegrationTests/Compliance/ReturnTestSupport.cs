using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Compliance.Contracts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Compliance;

/// <summary>A fixed residential policy source for the annual return and ENFIA tests.</summary>
internal sealed class FakePolicySource(IReadOnlyList<ResidentialPropertyPolicy> policies) : IResidentialPropertyPolicySource
{
    public Task<IReadOnlyList<ResidentialPropertyPolicy>> ListAsync(DateOnly periodFrom, DateOnly periodTo, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ResidentialPropertyPolicy>>([.. policies.Where(p => p.CoverEnd >= periodFrom && p.CoverStart <= periodTo)]);

    /// <summary>A complete, valid policy covering earthquake, fire and flood on the given days.</summary>
    public static ResidentialPropertyPolicy Policy(string number, string afm, string property, DateOnly start, DateOnly end, string registration, params string[] risks) => new(
        number, afm, "Test Owner " + number, start, end, risks.Length == 0 ? ["EARTHQUAKE", "FIRE", "FLOOD"] : risks, 120000.50m, "EUR", property,
        "Attiki", "Athens", "Test street", "12", "10557", "2", 85.5m, 1990, registration, null);
}

/// <summary>Shared HTTP plumbing of the BO-CMP-10 tests (annual returns and ENFIA) through the real Host.</summary>
public abstract class ReturnTestBase(PostgresFixture database) : IDisposable
{
    protected const string Officer = "Staff.ComplianceOfficer";

    // Valid Greek tax numbers (mod-11 check digit).
    protected const string AfmA = "094259216";
    protected const string AfmB = "094014201";
    protected const string AfmC = "123456783";

    private readonly List<ApiHostFactory> _roots = [];
    private readonly List<IDisposable> _factories = [];

    protected PostgresFixture Database { get; } = database;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        foreach (var factory in _factories)
        {
            factory.Dispose();
        }

        foreach (var root in _roots)
        {
            root.Dispose();
        }
    }

    internal HttpClient Client(IResidentialPropertyPolicySource? source, bool production = false)
    {
        var root = new ApiHostFactory(Database.AppConnectionString);
        _roots.Add(root);
        var factory = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            if (source is not null)
            {
                services.AddSingleton(source);
            }

            if (production)
            {
                services.AddSingleton<IHostEnvironment>(_ => new ProductionEnvironment("Production"));
            }
        }));
        _factories.Add(factory);
        return factory.CreateClient();
    }

    protected static async Task<(HttpResponseMessage Response, JsonNode? Body)> Call(HttpClient client, HttpMethod method, string path, string user, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, Officer);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(body);
        }

        var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    protected static async Task<JsonNode?> Ok(HttpClient client, string path, object body, string user)
    {
        var (response, result) = await Call(client, HttpMethod.Post, path, user, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, result?.ToJsonString());
        return result;
    }

    protected static async Task Fails(HttpClient client, string path, object body, string user, HttpStatusCode status, string code)
    {
        var (response, result) = await Call(client, HttpMethod.Post, path, user, body);
        response.StatusCode.ShouldBe(status, result?.ToJsonString());
        result.Text("code").ShouldBe(code);
    }

    protected async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database.SuperuserConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private sealed class ProductionEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "CoreIns.Host";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
