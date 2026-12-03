using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Migration.Contracts.Spi;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Migration;

/// <summary>BO-MIG-05: <c>mig.ImportContract.conformance</c> also runs each module importer with its sample payloads in dry run.</summary>
public sealed class ImportConformanceTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private const string Roles = "Platform.Admin,Staff.MigrationManager";

    [Theory]
    [InlineData("PTY")]
    [InlineData("BIL")]
    [InlineData("CLM")]
    [InlineData("CMP")]
    [InlineData("FIN")]
    [InlineData("POL")]
    [InlineData("RAT")]
    [InlineData("RI")]
    public async Task Every_module_importer_passes_its_dry_run_samples_and_leaves_no_rows(string module)
    {
        await using var host = new ApiHostFactory(database.AppConnectionString);
        var (response, body) = await SendAsync(host.CreateClient(), new { module });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var elements = body!["passFailPerContractElement"]!.AsArray();

        // TODO(hardening): CMP has no IMigrationReverser yet (its batches are NOT_REVERSIBLE); only that static element may fail.
        elements.Where(e => !e!["passed"]!.GetValue<bool>()).Select(e => e.Text("element"))
            .ShouldBe(module == "CMP" ? ["IMigrationReverser"] : [], body.ToJsonString());
        elements.Count(e => e.Text("element").StartsWith("Sample:", StringComparison.Ordinal)).ShouldBeGreaterThanOrEqualTo(2);
        elements.ShouldContain(e => e.Text("element") == "Sample:" + SampleName(elements, "/valid"));
        if (module != "CMP")
        {
            elements.Single(e => e.Text("element") == "Reverse:leaves-no-rows")!["passed"]!.GetValue<bool>().ShouldBeTrue();
        }
    }

    [Fact]
    public async Task A_broken_importer_fails_with_the_sample_element_named()
    {
        await using var root = new ApiHostFactory(database.AppConnectionString);
        await using var factory = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMigrationImporter>(new Lenient("DOC"));
            services.AddScoped<IMigrationConformanceSamples>(_ => new SampleSet("DOC"));
        }));
        var (response, body) = await SendAsync(factory.CreateClient(), new { module = "DOC", operation = "import" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["passed"]!.GetValue<bool>().ShouldBeFalse();
        var elements = body["passFailPerContractElement"]!.AsArray();
        elements.Single(e => e.Text("element") == "Sample:Party/good")!["passed"]!.GetValue<bool>().ShouldBeTrue();
        var bad = elements.Single(e => e.Text("element") == "Sample:Party/bad-accepted");
        bad!["passed"]!.GetValue<bool>().ShouldBeFalse();
        bad.Text("detail").ShouldContain("MIG-ERR-VALIDATION");
    }

    private static string SampleName(JsonArray elements, string suffix) =>
        elements.Select(e => e.Text("element")).First(n => n.EndsWith(suffix, StringComparison.Ordinal))["Sample:".Length..];

    private static async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpClient client, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/mig/v1/import-contracts/conformance", UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, Roles);
        request.Headers.Add(TestAuthHandler.UserHeader, "alice");
        request.Headers.AcceptLanguage.ParseAdd("en");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(body);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    /// <summary>Accepts everything, including what it should refuse.</summary>
    private sealed class Lenient(string module) : IMigrationImporter
    {
        public string ModuleName => module;

        public Task<ImportOutcome> ImportAsync(MigrationImportItem item, MigrationImportContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportOutcome(ImportStatus.Imported));
    }

    private sealed class SampleSet(string module) : IMigrationConformanceSamples
    {
        public string ModuleName => module;

        public IReadOnlyList<ConformanceSample> Samples { get; } =
        [
            new("good", "Party", "C-1", JsonDocument.Parse("{}").RootElement.Clone(), Valid: true),
            new("bad-accepted", "Party", "C-2", JsonDocument.Parse("{}").RootElement.Clone(), Valid: false),
        ];
    }
}
