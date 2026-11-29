using CoreIns.CountryPacks.CY;
using CoreIns.CountryPacks.CY.Claims;
using CoreIns.CountryPacks.GR.Configuration;
using CoreIns.Modules.Market.Domain;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Services;
using CoreIns.Platform.Errors;
using Microsoft.Extensions.Configuration;

namespace CoreIns.IntegrationTests.Market;

/// <summary>mkt.Capability.get for cap.clm.friendly_settlement (REQ-MKT-004; GR on, CY off) and the dead-key guard (PITFALLS 37). No database.</summary>
public sealed class CapabilityServiceTests
{
    private static MarketCapabilityService Service(string country = "GR", params IPackConfigurationSource[] sources) =>
        new(new StaticConfigurationStates(new ConfigurationCatalogue(sources.Length == 0 ? [new GrPackConfiguration(), new CyTreatmentRules()] : sources, SystemClock.Instance.Now)),
            SystemClock.Instance,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Stamp:Country"] = country }).Build());

    /// <summary>The GR pack at 0.3.0 (before the capability rows), to prove that a version bump changes the state hash.</summary>
    private sealed class GrBefore : IPackConfigurationSource
    {
        private readonly GrPackConfiguration _gr = new();

        public string PackId => _gr.PackId;

        public string PackVersion => GrPackConfiguration.ThirdVersion;

        public string Country => _gr.Country;

        public IReadOnlyList<PackConfigValue> Values => _gr.Versions.Single(v => v.Version == GrPackConfiguration.ThirdVersion).Values;
    }

    [Theory]
    [InlineData("GR", true)]
    [InlineData("CY", false)]
    public async Task Friendly_settlement_is_on_for_GR_and_off_for_CY(string scope, bool enabled)
    {
        var response = await Service().GetAsync(@switch: IFriendlySettlementClearing.CapabilityKey, scope: scope, cancellationToken: TestContext.Current.CancellationToken);
        response.State!.Value.GetProperty("enabled").GetBoolean().ShouldBe(enabled);
        response.State.Value.GetProperty("reversible").GetBoolean().ShouldBeTrue();
        response.Source!.Value.GetProperty("kind").GetString().ShouldBe("PACK_DATA");
        response.Source.Value.GetProperty("packVersion").GetString().ShouldBe(scope == "GR" ? GrPackConfiguration.Version : CyTreatmentRules.Version);
    }

    [Fact]
    public async Task A_pack_version_without_the_capability_row_resolves_off_with_a_different_state_hash()
    {
        var before = await Service("GR", new GrBefore()).GetAsync(@switch: CapabilityCatalogue.FriendlySettlement, cancellationToken: TestContext.Current.CancellationToken);
        var after = await Service("GR", new GrPackConfiguration()).GetAsync(@switch: CapabilityCatalogue.FriendlySettlement, cancellationToken: TestContext.Current.CancellationToken);

        before.State!.Value.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        before.Source!.Value.GetProperty("kind").GetString().ShouldBe("DEFAULT_OFF");
        after.State!.Value.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        before.Source.Value.GetProperty("configurationHash").GetString().ShouldNotBe(after.Source!.Value.GetProperty("configurationHash").GetString());
    }

    [Fact]
    public async Task A_jurisdiction_without_a_pack_is_off()
    {
        var response = await Service().GetAsync(@switch: CapabilityCatalogue.FriendlySettlement, scope: "DE", cancellationToken: TestContext.Current.CancellationToken);
        response.State!.Value.GetProperty("enabled").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task The_scope_defaults_to_the_stamp_country()
    {
        var response = await Service("CY").GetAsync(@switch: IFriendlySettlementClearing.CapabilityKey, cancellationToken: TestContext.Current.CancellationToken);
        response.State!.Value.GetProperty("enabled").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task An_unknown_switch_is_refused_and_the_validator_rejects_a_key_the_code_never_looks_up()
    {
        await Should.ThrowAsync<DomainException>(async () => await Service().GetAsync(@switch: "cap.unknown.thing", cancellationToken: TestContext.Current.CancellationToken));
        Should.Throw<DomainException>(() => CapabilityCatalogue.Validate(["cap.clm.friendly_settlement", "cap.never.looked_up"]));
        CapabilityCatalogue.Validate([CapabilityCatalogue.FriendlySettlement]);
    }

    [Fact]
    public async Task Cyprus_pack_agrees_with_the_capability_off()
    {
        var spi = new CyFriendlySettlementClearing();
        var facts = new FsClaimFacts
        {
            LegalEntityId = Guid.CreateVersion7(), ClaimId = Guid.CreateVersion7(), AccidentDate = new DateOnly(2026, 10, 1), ProductLine = "MOTOR",
            AccidentInCountry = true, VehicleCount = 2, InsuredFaultPercent = 0m, DamageTypes = ["MATERIAL_DAMAGE"],
            Amount = new SpiMoney(100m, "EUR"), JointReport = false,
        };
        (await spi.EvaluateEligibilityAsync(facts, TestContext.Current.CancellationToken)).Result.ShouldBe(FsEligibilityResult.NotApplicable);
    }
}
