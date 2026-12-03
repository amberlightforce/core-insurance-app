using System.Net;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Domain;
using CoreIns.Modules.Market.Services;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Market;

/// <summary>BO-MKT-10: mkt.RiskLocation.resolve, mkt.CrossBorder.check and mkt.CrossBorder.basis. The service tests need no database.</summary>
public sealed class RiskLocationCrossBorderTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static Task<RiskLocationResolveResponse> Resolve(RiskLocationResolveRequest request) => new MarketRiskLocationService().ResolveAsync(request, Ct);

    private static MarketCrossBorderService CrossBorder(params CrossBorderAuthorisation[] entries) => new(new CrossBorderRegister(entries), SystemClock.Instance);

    private static Task<CrossBorderCheckResponse> Check(MarketCrossBorderService service, string entity, string host, string? cls = null, string? validAt = null) =>
        service.CheckAsync(new CrossBorderCheckRequest { Entity = entity, HostState = host, Class = cls }, validAt is null ? null : ValidAt.From(BusinessDate.Parse(validAt)), Ct);

    [Fact]
    public async Task A_building_is_located_where_it_stands_and_carries_the_postcode_area_and_nuts()
    {
        var r = await Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Building,
            Attributes = new RiskLocationAttributes { PropertyCountry = "gr", Postcode = "104 31" },
        });
        r.Jurisdiction.Country.ShouldBe("GR");
        r.Jurisdiction.Postcode.ShouldBe("10431");
        r.Jurisdiction.PostcodeArea.ShouldBe("104"); // same cut as POL's RiskPostcodeArea (first three digits)
        r.Jurisdiction.Subdivision.ShouldBe("EL30");
        r.RuleApplied.Code.ShouldBe("SII-13-13-BUILDINGS");
        r.FailClosed.ShouldBeTrue();
        r.UsableInProduction.ShouldBe(false);
    }

    [Fact]
    public async Task A_vehicle_follows_its_registration_State_not_the_policyholder()
    {
        var r = await Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Vehicle,
            Attributes = new RiskLocationAttributes { RegistrationCountry = "CY" },
            Policyholder = new RiskLocationPolicyholder { ResidenceCountry = "GR" },
        });
        r.Jurisdiction.Country.ShouldBe("CY");
        r.RuleApplied.Code.ShouldBe("SII-13-13-VEHICLES");
    }

    [Fact]
    public async Task Short_travel_follows_the_State_the_policy_was_taken_out_in_and_long_travel_follows_residence()
    {
        RiskLocationResolveRequest Travel(string end) => new()
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Travel,
            Attributes = new RiskLocationAttributes { PolicyTakenOutCountry = "GR", TravelStart = BusinessDate.Parse("2027-01-10"), TravelEnd = BusinessDate.Parse(end) },
            Policyholder = new RiskLocationPolicyholder { ResidenceCountry = "CY" },
        };

        var shortTrip = await Resolve(Travel("2027-05-10")); // exactly four months
        shortTrip.Jurisdiction.Country.ShouldBe("GR");
        shortTrip.RuleApplied.Code.ShouldBe("SII-13-13-TRAVEL");

        var longTrip = await Resolve(Travel("2027-05-11"));
        longTrip.Jurisdiction.Country.ShouldBe("CY");
        longTrip.RuleApplied.Code.ShouldBe("SII-13-13-RESIDENCE");
        longTrip.Notes!.ShouldContain(n => n.Contains("residence rule"));
    }

    [Fact]
    public async Task Otherwise_the_residence_or_for_a_legal_person_the_establishment_decides()
    {
        var person = await Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Other,
            Policyholder = new RiskLocationPolicyholder { ResidenceCountry = "GR", ResidencePostcode = "54623", EstablishmentCountry = "CY" },
        });
        person.Jurisdiction.Country.ShouldBe("GR");
        person.Jurisdiction.Subdivision.ShouldBe("EL52");

        var company = await Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Other,
            Policyholder = new RiskLocationPolicyholder { LegalPerson = true, ResidenceCountry = "GR", EstablishmentCountry = "CY", EstablishmentPostcode = "1060" },
        });
        company.Jurisdiction.Country.ShouldBe("CY");
        company.Jurisdiction.Subdivision.ShouldBe("CY00");
    }

    [Fact]
    public async Task An_unknown_postcode_gives_the_State_without_a_subdivision_and_a_State_without_a_scheme_still_resolves()
    {
        var unknown = await Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Building, Attributes = new RiskLocationAttributes { PropertyCountry = "GR", Postcode = "99999" },
        });
        unknown.Jurisdiction.Subdivision.ShouldBeNull();
        unknown.Jurisdiction.PostcodeArea.ShouldBe("999");

        var other = await Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Building, Attributes = new RiskLocationAttributes { PropertyCountry = "FR", Postcode = "75001" },
        });
        other.Jurisdiction.Country.ShouldBe("FR");
        other.Jurisdiction.PostcodeArea.ShouldBeNull();
        other.FailClosed.ShouldBeTrue();
    }

    [Fact]
    public async Task Missing_or_malformed_inputs_are_refused()
    {
        await Should.ThrowAsync<DomainException>(() => Resolve(new RiskLocationResolveRequest { RiskType = RiskLocationResolveRequest.RiskTypeValue.Building }));
        await Should.ThrowAsync<DomainException>(() => Resolve(new RiskLocationResolveRequest { RiskType = RiskLocationResolveRequest.RiskTypeValue.Other }));
        await Should.ThrowAsync<DomainException>(() => Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Building, Attributes = new RiskLocationAttributes { PropertyCountry = "GRC" },
        }));
        await Should.ThrowAsync<DomainException>(() => Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Building, Attributes = new RiskLocationAttributes { PropertyCountry = "GR", Postcode = "12" },
        }));
        await Should.ThrowAsync<DomainException>(() => Resolve(new RiskLocationResolveRequest
        {
            RiskType = RiskLocationResolveRequest.RiskTypeValue.Travel,
            Attributes = new RiskLocationAttributes { PolicyTakenOutCountry = "GR", TravelStart = BusinessDate.Parse("2027-02-01"), TravelEnd = BusinessDate.Parse("2027-01-01") },
        }));
    }

    [Fact]
    public async Task A_Cypriot_risk_with_a_Greek_insurer_is_FOS_and_not_authorised_without_a_record()
    {
        var r = await Check(CrossBorder(), "GR-TEST", "cy", "motor", "2027-03-01");
        r.DomesticFosFoe.ShouldBe(CrossBorderCheckResponse.DomesticFosFoeValue.Fos);
        r.Authorised.ShouldBeFalse();
        r.Reason.ShouldBe(CrossBorderCheckResponse.ReasonValue.NoAuthorisationOnRecord);
        r.FailClosed.ShouldBeTrue();
        r.TaxBasis!.Jurisdiction.ShouldBe("CY");
        r.TaxBasis.Basis.ShouldBe(CrossBorderTaxBasis.BasisValue.StateOfRiskLocation);
        r.TaxBasis.LegalStatus.ShouldBe("PendingOpinion");
        r.Class.ShouldBe("MOTOR");
    }

    [Fact]
    public async Task A_Greek_risk_with_a_Greek_insurer_is_domestic_and_usable()
    {
        var r = await Check(CrossBorder(), "GR-TEST", "GR");
        r.DomesticFosFoe.ShouldBe(CrossBorderCheckResponse.DomesticFosFoeValue.Domestic);
        r.Authorised.ShouldBeTrue();
        r.FailClosed.ShouldBeFalse();
        r.TaxBasis!.Basis.ShouldBe(CrossBorderTaxBasis.BasisValue.HomeState);
    }

    [Fact]
    public async Task A_registered_authorisation_covers_its_class_and_dates_and_foe_outranks_fos()
    {
        var fos = new CrossBorderAuthorisation("XB-1", "GR", "CY", BusinessBasis.Fos, ["MOTOR"], BusinessDate.Parse("2027-01-01"), BusinessDate.Parse("2027-12-31"), LegalStatus.Unverified);
        var foe = new CrossBorderAuthorisation("XB-2", "GR", "CY", BusinessBasis.Foe, [], BusinessDate.Parse("2027-06-01"), null, LegalStatus.Unverified);
        var service = CrossBorder(fos, foe);

        var inside = await Check(service, "GR-TEST", "CY", "MOTOR", "2027-03-01");
        inside.Authorised.ShouldBeTrue();
        inside.Reason.ShouldBe(CrossBorderCheckResponse.ReasonValue.Authorised);
        inside.DomesticFosFoe.ShouldBe(CrossBorderCheckResponse.DomesticFosFoeValue.Fos);
        inside.Authorisation!.Ref.ShouldBe("XB-1");
        inside.FailClosed.ShouldBeTrue(); // the tax basis is pending an opinion

        (await Check(service, "GR-TEST", "CY", "PROPERTY", "2027-03-01")).Authorised.ShouldBeFalse(); // class not covered
        (await Check(service, "GR-TEST", "CY", "MOTOR", "2026-12-31")).Authorised.ShouldBeFalse(); // before the start
        var later = await Check(service, "GR-TEST", "CY", "MOTOR", "2027-07-01");
        later.DomesticFosFoe.ShouldBe(CrossBorderCheckResponse.DomesticFosFoeValue.Foe);
        later.Authorisation!.Ref.ShouldBe("XB-2");
        (await Check(service, "GR-TEST", "DE", "MOTOR", "2027-07-01")).Authorised.ShouldBeFalse(); // another host State
    }

    [Fact]
    public async Task Check_refuses_a_bad_entity_or_host_State()
    {
        await Should.ThrowAsync<DomainException>(() => Check(CrossBorder(), "GREECE", "CY"));
        await Should.ThrowAsync<DomainException>(() => Check(CrossBorder(), "GR-TEST", "CYP"));
        await Should.ThrowAsync<DomainException>(() => Check(CrossBorder(), "GR-TEST", ""));
    }

    [Fact]
    public async Task Basis_gives_the_same_answer_as_check_with_the_dates_read_in_Athens()
    {
        var service = CrossBorder();
        var basis = await service.BasisAsync("GR-TEST", "CY", "MOTOR", ValidAt.From(Instant.FromUtc(2027, 3, 1, 22, 30)));
        basis.DomesticFosFoe.ShouldBe(CrossBorderBasisResponse.DomesticFosFoeValue.Fos);
        basis.Reason.ShouldBe(CrossBorderBasisResponse.ReasonValue.NoAuthorisationOnRecord);
        basis.ValidAt.ShouldBe(BusinessDate.Parse("2027-03-02")); // 22:30Z on 1 March is 00:30 on 2 March in Athens
    }

    [Fact]
    public void The_pack_free_register_is_empty_by_default_and_Unverified_values_never_count_as_usable()
    {
        new CrossBorderRegister().Entries.ShouldBeEmpty();
        RiskLocationRules.Buildings.LegalStatus.ShouldBe(LegalStatus.Unverified);
    }
}

/// <summary>BO-MKT-10 over HTTP on the full host: routing, validAt, permissions and problem codes.</summary>
public sealed class RiskLocationCrossBorderApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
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

    [Fact]
    public async Task Resolve_and_check_and_basis_are_served_without_an_idempotency_key()
    {
        var (resolve, resolved) = await SendAsync(_client, HttpMethod.Post, "/api/mkt/v1/risk-locations/resolve",
            new { riskType = "BUILDING", attributes = new { propertyCountry = "CY", postcode = "1060" } }, withKey: false);
        resolve.StatusCode.ShouldBe(HttpStatusCode.OK, resolved?.ToJsonString());
        resolved.Text("jurisdiction.country").ShouldBe("CY");
        resolved.Text("ruleApplied.code").ShouldBe("SII-13-13-BUILDINGS");

        var (check, checkBody) = await SendAsync(_client, HttpMethod.Post, "/api/mkt/v1/cross-borders/check?validAt=2027-03-01",
            new { entity = "GR-TEST", hostState = "CY", @class = "MOTOR" }, withKey: false);
        check.StatusCode.ShouldBe(HttpStatusCode.OK, checkBody?.ToJsonString());
        checkBody.Text("domesticFosFoe").ShouldBe("FOS");
        checkBody.Text("authorised").ShouldBe("false", StringCompareShould.IgnoreCase);
        checkBody.Text("validAt").ShouldBe("2027-03-01");

        var (basis, basisBody) = await SendAsync(_client, HttpMethod.Get, "/api/mkt/v1/cross-borders/basis?entity=GR-TEST&hostState=GR&class=MOTOR");
        basis.StatusCode.ShouldBe(HttpStatusCode.OK, basisBody?.ToJsonString());
        basisBody.Text("domesticFosFoe").ShouldBe("DOMESTIC");
    }

    [Fact]
    public async Task A_bad_request_is_a_validation_problem_and_a_foreign_role_is_forbidden()
    {
        var (bad, body) = await SendAsync(_client, HttpMethod.Post, "/api/mkt/v1/risk-locations/resolve", new { riskType = "BUILDING" }, withKey: false);
        bad.StatusCode.ShouldBe((HttpStatusCode)422);
        body.Text("code").ShouldBe("MKT-ERR-CFG-VALIDATION");

        var (badDate, _) = await SendAsync(_client, HttpMethod.Get, "/api/mkt/v1/cross-borders/basis?entity=GR-TEST&hostState=CY&validAt=nonsense");
        badDate.StatusCode.ShouldBe((HttpStatusCode)422);

        var (denied, _) = await SendAsync(_client, HttpMethod.Get, "/api/mkt/v1/cross-borders/basis?entity=GR-TEST&hostState=CY", roles: "Staff.Claims");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
