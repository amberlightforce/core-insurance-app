using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Product;
using static CoreIns.IntegrationTests.Party.PartyApi;
using static CoreIns.IntegrationTests.Product.ProductApi;

namespace CoreIns.IntegrationTests.Product;

/// <summary>BO-PFC-07: renewal version conversion (pfc.RenewalConversion.convert) between MOTOR-GR 1.0 and 1.1.</summary>
public sealed class RenewalConversionTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Path = "/api/pfc/v1/renewal-conversions/convert";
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

    private static JsonObject Definition(string json, string code, Action<JsonObject>? edit = null)
    {
        var definition = JsonNode.Parse(json)!.AsObject();
        definition["product"]!["code"] = code;
        edit?.Invoke(definition);
        return definition;
    }

    private async Task<(string Hash10, string Hash11)> ImportBothAsync(string code, Action<JsonObject>? edit11 = null)
    {
        var (_, v10) = await ImportAsync(_client, Definition(ProductSeeds.MotorPrivateCarJson(), code));
        var (_, v11) = await ImportAsync(_client, Definition(ProductSeeds.MotorPrivateCar11Json(), code, edit11));
        return (v10.Text("artefactHash"), v11.Text("artefactHash"));
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> ConvertAsync(string source, string target, object selections) =>
        SendAsync(_client, HttpMethod.Post, Path, new { sourceHash = source, targetHash = target, termSelections = selections, renewalDate = "2026-11-01" }, Staff, withKey: false);

    private static object Selections(params object[] extraCoverages) => new
    {
        elements = new object[]
        {
            new { element = "policyLine", id = "pl", fields = new Dictionary<string, string>() },
            new
            {
                element = "vehicle", id = "v1", parent = "pl",
                fields = new Dictionary<string, string>
                {
                    ["registrationNumber"] = "ABC1234", ["make"] = "Toyota", ["model"] = "Yaris", ["firstRegistrationYear"] = "2020",
                    ["engineCapacityCc"] = "1500", ["powerKw"] = "74", ["fuelType"] = "PETROL", ["usage"] = "PRIVATE",
                    ["garagingPostcode"] = "11527", ["ownerType"] = "PERSON",
                },
            },
            new { element = "driver", id = "d1", parent = "pl", fields = new Dictionary<string, string> { ["dateOfBirth"] = "1985-04-12", ["licenceIssueDate"] = "2005-06-01" } },
        },
        coverages = new object[] { new { coverage = "MTPL", terms = new Dictionary<string, string> { ["BI_PER_PERSON"] = "BI-1300K", ["PD_PER_ACCIDENT"] = "PD-1300K" } } }
            .Concat(extraCoverages).ToArray(),
    };

    [Fact]
    public async Task REQ_PFC_008_a_1_0_risk_converts_to_1_1_with_nothing_unmapped()
    {
        var (hash10, hash11) = await ImportBothAsync("MOTOR-RC-A");
        var (ok, body) = await ConvertAsync(hash10, hash11, Selections());
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["unmapped"]!.AsArray().Count.ShouldBe(0);
        body["referrals"]!.AsArray().Count.ShouldBe(0, body.ToJsonString());
        body["convertedSelections"]!["elements"]!.AsArray().Count.ShouldBe(3);
        body["convertedSelections"]!["elements"]![1]!["fields"]!["make"]!.GetValue<string>().ShouldBe("Toyota");
        body["convertedSelections"]!["coverages"]![0]!["terms"]!["BI_PER_PERSON"]!.GetValue<string>().ShouldBe("BI-1300K");
        body.Text("nonRenewDecision.renew").ShouldBe("true");
    }

    [Fact]
    public async Task REQ_PFC_008_an_unknown_coverage_and_field_land_in_unmapped_and_a_mapped_coverage_is_renamed()
    {
        var (hash10, hash11) = await ImportBothAsync("MOTOR-RC-B", d =>
        {
            var rules = d["references"]!["renewalConversion"]!.AsObject();
            rules["coverageMap"] = new JsonObject { ["OLD-GLASS"] = "WINDSCREEN" };
            rules["fieldDefaults"] = new JsonObject { ["vehicle.vehicleValue"] = "9000" };
        });
        var selections = Selections(
            new { coverage = "GONE-COVER", terms = new Dictionary<string, string>() },
            new { coverage = "OLD-GLASS", terms = new Dictionary<string, string>() });
        var (ok, body) = await ConvertAsync(hash10, hash11, selections);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());

        var unmapped = body!["unmapped"]!.AsArray();
        unmapped.Count.ShouldBe(1, body.ToJsonString());
        unmapped[0]!["kind"]!.GetValue<string>().ShouldBe("COVERAGE");
        unmapped[0]!["code"]!.GetValue<string>().ShouldBe("GONE-COVER");

        var coverages = body["convertedSelections"]!["coverages"]!.AsArray().Select(c => c!["coverage"]!.GetValue<string>()).ToList();
        coverages.ShouldBe(["MTPL", "WINDSCREEN"]);
        body["convertedSelections"]!["elements"]![1]!["fields"]!["vehicleValue"]!.GetValue<string>().ShouldBe("9000");
    }

    [Fact]
    public async Task REQ_PFC_008_a_target_without_conversion_rules_is_refused_and_an_unknown_hash_is_404()
    {
        var (hash10, hash11) = await ImportBothAsync("MOTOR-RC-C", d => d["references"]!.AsObject().Remove("renewalConversion"));
        var (none, noneBody) = await ConvertAsync(hash10, hash11, Selections());
        none.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, noneBody?.ToJsonString());
        noneBody.Text("code").ShouldBe("PFC-ERR-NO-CONVERSION-RULES");

        var (unknown, _) = await ConvertAsync(hash10, new string('a', 64), Selections());
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
