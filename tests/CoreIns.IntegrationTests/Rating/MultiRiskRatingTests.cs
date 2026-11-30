using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Rating.Contracts;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Domain;
using CoreIns.Modules.Rating.Services;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.Testing.Contracts.Fakes.Market;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Rating.RatingTestSupport;
using Handling = CoreIns.Modules.Rating.Contracts.Api.ProrationAnnualRate.HandlingValue;

namespace CoreIns.IntegrationTests.Rating;

/// <summary>
/// BO-RAT-10: several vehicles and drivers in one segment (<c>vehicles[]</c> + <c>drivers[]</c>, one rating unit per vehicle with its own
/// drivers) and short-term segments in the new-business modes. The engine tests need no database; the service tests run on a real PostgreSQL 17
/// with the MKT double. Every number is illustrative test data (D-SLC-04).
/// </summary>
public sealed class MultiRiskEngineTests
{
    private static readonly DateOnly Basis = new(2026, 11, 1);

    private static CompiledArtefact Artefact()
    {
        var tables = BuiltInArtefacts.Tables().Select(t => CompiledArtefact.CompileTable(t)).ToList();
        var definition = BuiltInArtefacts.Definition(
            BuiltInArtefacts.DefaultProductCode, BuiltInArtefacts.DefaultProductVersion, tables.ToDictionary(t => t.Dto.Code, t => t.Hash));
        var byHash = tables.ToDictionary(t => t.Hash, t => t.Dto);
        return CompiledArtefact.Compile(definition, h => byHash[h]);
    }

    private static JsonObject Vehicle(string id, int cc = 1400, string year = "2020") => new()
    {
        ["elementId"] = id, ["firstRegistrationYear"] = int.Parse(year, CultureInfo.InvariantCulture), ["engineCapacityCc"] = cc, ["vehicleValue"] = "15000.00",
    };

    private static JsonObject Driver(string id, string birthDate, int claims = 0, string? vehicle = null)
    {
        var driver = new JsonObject { ["elementId"] = id, ["dateOfBirth"] = birthDate, ["claimsLast5Years"] = claims };
        if (vehicle is not null)
        {
            driver["vehicleElementId"] = vehicle;
        }

        return driver;
    }

    private static JsonObject Tree(JsonArray vehicles, JsonArray drivers, params string[] coverages) => new()
    {
        ["vehicles"] = vehicles,
        ["drivers"] = drivers,
        ["coverages"] = new JsonArray((coverages.Length == 0 ? ["MTPL"] : coverages).Select(c => (JsonNode)c).ToArray()),
    };

    private static IReadOnlyList<MotorRisk> ParseAll(JsonObject tree) => MotorRisk.ParseAll(JsonSerializer.SerializeToElement(tree), "seg-1");

    private static decimal Rate(MotorRisk risk, string coverage = "MTPL") => RatingEngine.RateCoverage(Artefact(), risk, coverage, Basis).Premium;

    [Fact]
    public void Two_vehicles_with_their_own_drivers_are_rated_per_vehicle_with_that_vehicles_driver_age()
    {
        var risks = ParseAll(Tree(
            [Vehicle("veh-1", 1400), Vehicle("veh-2", 1800)],
            [Driver("drv-1", "1985-06-15", vehicle: "veh-1"), Driver("drv-2", "2003-03-01", vehicle: "veh-2")]));

        risks.Select(r => r.VehicleElementId).ShouldBe(["veh-1", "veh-2"]);
        Rate(risks[0]).ShouldBe(121.50m); // 135.00 (1400 cc) x 1.0000 (age 41) x 0.9000 (no claims)
        Rate(risks[1]).ShouldBe(215.33m); // 165.00 (1800 cc) x 1.4500 (age 23) x 0.9000 = 215.325, half up
    }

    [Fact]
    public void Two_drivers_on_one_vehicle_are_priced_on_the_youngest_and_the_highest_claim_count()
    {
        var risks = ParseAll(Tree([Vehicle("veh-1")], [Driver("drv-1", "1985-06-15", claims: 2), Driver("drv-2", "2003-03-01", claims: 0)]));

        risks.Count.ShouldBe(1);
        risks[0].Drivers.Count.ShouldBe(2);
        risks[0].ClaimsLast5Years.ShouldBe(2);
        Rate(risks[0]).ShouldBe(244.69m); // 135.00 x 1.4500 (youngest, 23) x 1.2500 (2 claims) = 244.6875, half up
    }

    [Fact]
    public void A_driver_without_a_vehicle_drives_every_vehicle()
    {
        var risks = ParseAll(Tree([Vehicle("veh-1"), Vehicle("veh-2")], [Driver("drv-1", "1985-06-15"), Driver("drv-2", "2003-03-01")]));

        risks.ShouldAllBe(r => r.Drivers.Count == 2);
        risks.Select(r => Rate(r)).ShouldBe([176.18m, 176.18m]); // 135.00 x 1.4500 x 0.9000 = 176.175, half up, on both vehicles
    }

    [Fact]
    public void A_vehicle_can_name_its_own_coverages()
    {
        var tree = Tree([Vehicle("veh-1"), Vehicle("veh-2")], [Driver("drv-1", "1985-06-15")], "MTPL");
        tree["vehicles"]![1]!["coverages"] = new JsonArray("WINDSCREEN", "MTPL");

        var risks = ParseAll(tree);

        risks[0].Coverages.ShouldBe(["MTPL"]);
        risks[1].Coverages.ShouldBe(["MTPL", "WINDSCREEN"]);
    }

    [Fact]
    public void The_single_form_and_a_one_entry_repeated_form_are_the_same_normalised_input()
    {
        var single = MotorRisk.Parse(JsonSerializer.SerializeToElement(RiskTree()), "seg-1");
        var repeated = MotorRisk.Parse(
            JsonSerializer.SerializeToElement(Tree([new JsonObject
            {
                ["elementId"] = "veh-1", ["firstRegistrationYear"] = 2020, ["engineCapacityCc"] = 1400, ["vehicleValue"] = "15000.00", ["usage"] = "PRIVATE",
            }], [Driver("drv-1", "1985-06-15")], "MTPL", "OWN-DAMAGE", "WINDSCREEN")), "seg-1");

        repeated.ToNormalised(Basis).ToJsonString().ShouldBe(single.ToNormalised(Basis).ToJsonString());
        single.ToNormalised(Basis).ContainsKey("driver").ShouldBeTrue(); // the stored shape of a one-driver risk (and its hash) is unchanged
        single.ToNormalised(Basis).ContainsKey("drivers").ShouldBeFalse();
    }

    [Fact]
    public void A_multi_driver_risk_survives_the_normalise_and_rebuild_round_trip()
    {
        var risk = ParseAll(Tree([Vehicle("veh-1")], [Driver("drv-1", "1985-06-15", 1), Driver("drv-2", "2003-03-01", 0)]))[0];
        var normalised = risk.ToNormalised(Basis);

        normalised.ContainsKey("drivers").ShouldBeTrue();
        var rebuilt = MotorRisk.FromNormalised(normalised, Basis);

        rebuilt.ToNormalised(Basis).ToJsonString().ShouldBe(normalised.ToJsonString());
        Rate(rebuilt).ShouldBe(Rate(risk));
    }

    [Fact]
    public void Input_that_mixes_the_forms_or_names_unknown_things_is_refused_with_RAT_ERR_INPUT()
    {
        var mixed = Tree([Vehicle("veh-1")], [Driver("drv-1", "1985-06-15")]);
        mixed["vehicle"] = Vehicle("veh-x");
        var duplicate = Tree([Vehicle("veh-1"), Vehicle("veh-1")], [Driver("drv-1", "1985-06-15")]);
        var unknownVehicle = Tree([Vehicle("veh-1")], [Driver("drv-1", "1985-06-15", vehicle: "veh-9")]);
        var driverless = Tree([Vehicle("veh-1"), Vehicle("veh-2")], [Driver("drv-1", "1985-06-15", vehicle: "veh-1")]);
        var empty = Tree([], [Driver("drv-1", "1985-06-15")]);
        var tooMany = Tree(new JsonArray(Enumerable.Range(0, MotorRisk.MaxElements + 1).Select(i => (JsonNode)Vehicle($"veh-{i}")).ToArray()), [Driver("drv-1", "1985-06-15")]);

        foreach (var tree in new[] { mixed, duplicate, unknownVehicle, driverless, empty, tooMany })
        {
            Should.Throw<DomainException>(() => ParseAll(tree)).Error.Code.Value.ShouldBe("RAT-ERR-INPUT");
        }
    }

    [Fact]
    public void A_field_the_schema_does_not_declare_is_refused_inside_a_repeated_element_too()
    {
        var tree = Tree([Vehicle("veh-1")], [Driver("drv-1", "1985-06-15")]);
        tree["drivers"]![0]!["shoeSize"] = 43;

        Should.Throw<DomainException>(() => ParseAll(tree)).Error.Code.Value.ShouldBe("RAT-ERR-INPUT-UNDECLARED");

        // vehicleElementId and coverages are declared only in the repeated form
        var single = RiskTree();
        single["driver"]!["vehicleElementId"] = "veh-1";
        Should.Throw<DomainException>(() => MotorRisk.Parse(JsonSerializer.SerializeToElement(single), "seg-1")).Error.Code.Value.ShouldBe("RAT-ERR-INPUT-UNDECLARED");
    }

    [Fact]
    public void Parse_of_several_vehicles_is_refused_where_exactly_one_is_expected()
    {
        var tree = Tree([Vehicle("veh-1"), Vehicle("veh-2")], [Driver("drv-1", "1985-06-15")]);

        Should.Throw<DomainException>(() => MotorRisk.Parse(JsonSerializer.SerializeToElement(tree), "seg-1")).Error.Code.Value.ShouldBe("RAT-ERR-INPUT");
    }
}

/// <summary>The rating service with several vehicles and drivers, and with a short-term segment, on a real PostgreSQL 17.</summary>
public sealed class MultiRiskRatingTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private ApiHostFactory _baseFactory = null!;
    private WebApplicationFactory<Program> _factory = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _baseFactory = new ApiHostFactory(database.AppConnectionString);
        _factory = WithMarket(_baseFactory, MarketFake());
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _baseFactory.DisposeAsync();
    }

    private async Task<RateRateResponse> RateAsync(RateRateRequest request)
    {
        await using var scope = Scope(_factory.Services);
        return await scope.ServiceProvider.GetRequiredService<IRatingRateService>().RateAsync(request, Ct);
    }

    private static JsonObject TwoCars(params string[] coverages) => new()
    {
        ["vehicles"] = new JsonArray(
            new JsonObject { ["elementId"] = "veh-1", ["firstRegistrationYear"] = 2020, ["engineCapacityCc"] = 1400, ["vehicleValue"] = "15000.00", ["usage"] = "PRIVATE" },
            new JsonObject { ["elementId"] = "veh-2", ["firstRegistrationYear"] = 2024, ["engineCapacityCc"] = 1800, ["vehicleValue"] = "20000.00", ["usage"] = "PRIVATE" }),
        ["drivers"] = new JsonArray(
            new JsonObject { ["elementId"] = "drv-1", ["dateOfBirth"] = "1985-06-15", ["claimsLast5Years"] = 0, ["vehicleElementId"] = "veh-1" },
            new JsonObject { ["elementId"] = "drv-2", ["dateOfBirth"] = "2003-03-01", ["claimsLast5Years"] = 0, ["vehicleElementId"] = "veh-2" }),
        ["coverages"] = new JsonArray((coverages.Length == 0 ? ["MTPL", "OWN-DAMAGE"] : coverages).Select(c => (JsonNode)c).ToArray()),
    };

    [Fact]
    public async Task Two_vehicles_and_two_drivers_give_a_rate_and_a_tax_line_per_vehicle_and_coverage_and_the_totals_add_up()
    {
        var response = await RateAsync(RateRequest(TwoCars()));

        response.Rates!.Select(r => (r.ElementId, r.CoverageCode)).ShouldBe([("veh-1", "MTPL"), ("veh-1", "OWN-DAMAGE"), ("veh-2", "MTPL"), ("veh-2", "OWN-DAMAGE")]);
        Annual(response, "veh-1", "MTPL").ShouldBe(121.50m);
        Annual(response, "veh-1", "OWN-DAMAGE").ShouldBe(283.50m);
        Annual(response, "veh-2", "MTPL").ShouldBe(215.33m); // 165.00 x 1.45 (driver 23) x 0.90
        Annual(response, "veh-2", "OWN-DAMAGE").ShouldBe(602.91m); // 20000 x 0.0210 = 420.00 x 1.45 x 1.10 (2-year-old car) x 0.90 = 602.91
        response.Taxes!.Count.ShouldBe(4);
        response.Taxes.Select(t => t.ElementId).Distinct().Order().ShouldBe(["veh-1", "veh-2"]);
        response.Taxes.Single(t => t.ElementId == "veh-2" && t.CoverageCode == "MTPL").Amount.Amount.ShouldBe(32.30m); // 215.33 x 0.15 = 32.2995
        response.CoveragePremiumTotal!.Value.Amount.ShouldBe(121.50m + 283.50m + 215.33m + 602.91m);
        response.TaxTotal!.Value.Amount.ShouldBe(response.Taxes.Sum(t => t.Amount.Amount));
        response.GrossTotal!.Value.Amount.ShouldBe(response.CoveragePremiumTotal!.Value.Amount + response.TaxTotal!.Value.Amount);
    }

    private static decimal Annual(RateRateResponse response, string element, string coverage) =>
        response.Rates!.Single(r => r.ElementId == element && r.CoverageCode == coverage).AnnualRate;

    [Fact]
    public async Task A_vehicle_priced_alone_costs_the_same_as_in_a_two_vehicle_segment()
    {
        var together = await RateAsync(RateRequest(TwoCars("MTPL")));
        var second = TwoCars("MTPL");
        second["vehicles"]!.AsArray().RemoveAt(0);
        second["drivers"]!.AsArray().RemoveAt(0);
        var alone = await RateAsync(RateRequest(second));

        alone.Rates!.Single().AnnualRate.ShouldBe(Annual(together, "veh-2", "MTPL"));
        alone.Taxes!.Single().Amount.ShouldBe(together.Taxes!.Single(t => t.ElementId == "veh-2").Amount);
    }

    [Fact]
    public async Task The_single_form_and_the_repeated_form_with_one_vehicle_give_the_same_worksheet()
    {
        var single = await RateAsync(RateRequest(RiskTree()));
        var repeated = await RateAsync(RateRequest(new JsonObject
        {
            ["vehicles"] = new JsonArray(new JsonObject
            {
                ["elementId"] = "veh-1", ["registrationNumber"] = "YAA1234", ["firstRegistrationYear"] = 2020, ["engineCapacityCc"] = 1400, ["vehicleValue"] = "15000.00",
                ["usage"] = "PRIVATE",
            }),
            ["drivers"] = new JsonArray(new JsonObject { ["elementId"] = "drv-1", ["dateOfBirth"] = "1985-06-15", ["claimsLast5Years"] = 0 }),
            ["coverages"] = new JsonArray("MTPL", "OWN-DAMAGE", "WINDSCREEN"),
        }));

        repeated.WorksheetId.ShouldBe(single.WorksheetId);
        repeated.GrossTotal.ShouldBe(single.GrossTotal);
    }

    [Fact]
    public async Task A_multi_vehicle_worksheet_is_reperformed_to_the_same_hash_and_its_breakdown_reconciles()
    {
        var response = await RateAsync(RateRequest(TwoCars(), quoteId: Guid.CreateVersion7()));

        await using var scope = Scope(_factory.Services);
        var worksheets = scope.ServiceProvider.GetRequiredService<RatingWorksheetService>();
        var reperformed = await worksheets.ReperformAsync(new WorksheetReperformRequest { WorksheetId = response.WorksheetId }, Ct);
        reperformed.MatchResult!.Value.GetProperty("match").GetBoolean().ShouldBeTrue();
        reperformed.MatchResult.Value.GetProperty("drift").GetArrayLength().ShouldBe(0);

        var stored = (JsonObject)JsonNode.Parse((await worksheets.GetAsync(response.WorksheetId!.Value.ToString(), Ct)).Worksheet!.Value.GetRawText())!;
        var inputs = stored["inputs"]!.AsArray();
        inputs.Count.ShouldBe(2);
        inputs.Select(i => i!["risk"]!["vehicle"]!["elementId"]!.GetValue<string>()).ShouldBe(["veh-1", "veh-2"]);
        stored["taxes"]!.AsArray().ShouldAllBe(t => t!["elementId"] != null);

        var breakdown = BreakdownBuilder.Breakdown(stored, "customer", "en");
        breakdown["totals"]!["reconciled"]!.GetValue<bool>().ShouldBeTrue();
        var groups = breakdown["groupedLines"]!.AsArray();
        groups.Count.ShouldBe(4);
        groups.Select(g => g!["elementId"]!.GetValue<string>()).Distinct().Order().ShouldBe(["veh-1", "veh-2"]);
        groups.ShouldAllBe(g => g!["taxes"]!.AsArray().Count == 1);
    }

    [Fact]
    public async Task A_short_term_segment_is_rated_in_new_business_and_prorated_by_the_calculator()
    {
        // 1 Nov 2026 to 1 May 2027: six calendar months. The rates are annual; proration (BO-RAT-08) turns them into the term amount.
        var response = await RateAsync(RateRequest(TwoCars("MTPL"), periodEnd: "2027-05-01"));

        var rates = response.Rates!;
        rates.Select(r => r.AnnualRate).ShouldBe([121.50m, 215.33m]);
        var start = new BusinessDate(2026, 11, 1);
        var end = new BusinessDate(2027, 5, 1);
        var plan = ProrationCalculator.Prepare(new CalcInput(
            response.CoveragePremiumTotal!.Value.Currency, start, end, DayCountConvention.TermRatio, [new CalcSegment("seg-1", start, end, Reverse: false)],
            [.. rates.Select(r => new CalcLine("seg-1", r.ElementId, r.CoverageCode, r.ChargeType.ToString(), "PREMIUM", r.AnnualRate, Handling.Proratable))]));

        plan.TermMonths.ShouldBe(6);
        plan.Lines.Select(l => l.Unrounded).ShouldBe([60.75m, 107.665m]); // half the annual rate each (half of 215.33 is exactly 107.665)
    }

    [Theory]
    [InlineData("FULL", "2027-05-01", true)]
    [InlineData("QUICK", "2027-05-01", true)]
    [InlineData("DRY_RUN", "2027-01-15", true)]
    [InlineData("FULL", "2027-11-01", true)]
    [InlineData("FULL", "2028-11-01", false)] // longer than a year
    [InlineData("RENEWAL", "2027-05-01", false)] // a renewal stays a full annual term
    public async Task The_new_business_modes_accept_a_term_up_to_a_year_and_renewal_stays_annual(string mode, string end, bool allowed)
    {
        var request = RateRequest(mode: mode, periodEnd: end);
        if (allowed)
        {
            (await RateAsync(request)).Rates!.Count.ShouldBe(3);
        }
        else
        {
            (await Should.ThrowAsync<DomainException>(() => RateAsync(request))).Error.Code.Value.ShouldBe("RAT-ERR-PERIOD");
        }
    }
}
