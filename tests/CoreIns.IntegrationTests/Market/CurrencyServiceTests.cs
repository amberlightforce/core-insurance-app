using System.Text.Json;
using CoreIns.CountryPacks.CY;
using CoreIns.CountryPacks.GR.Configuration;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Domain;
using CoreIns.Modules.Market.Services;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using Microsoft.Extensions.Configuration;

namespace CoreIns.IntegrationTests.Market;

/// <summary>BO-MKT-08: mkt.Currency.rule, mkt.Currency.convertFixed and mkt.Changeover.configuration. No database.</summary>
public sealed class CurrencyServiceTests
{
    private static MarketCurrencyService Service(string country = "GR") =>
        new(new StaticConfigurationStates(new ConfigurationCatalogue([new GrPackConfiguration(), new CyTreatmentRules()], SystemClock.Instance.Now)),
            SystemClock.Instance,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Stamp:Country"] = country }).Build());

    private static async Task<(string Amount, string Currency)> Convert(decimal amount, string from, string to, string? plan = null)
    {
        var response = await Service().ConvertFixedAsync(
            new CurrencyConvertFixedRequest
            {
                Amount = new Money(amount, Currency.FromCode(from)),
                From = JsonSerializer.SerializeToElement(from),
                To = JsonSerializer.SerializeToElement(to),
                Plan = plan is null ? null : JsonSerializer.SerializeToElement(plan),
            },
            TestContext.Current.CancellationToken);
        var c = response.Converted!.Value;
        return (c.GetProperty("amount").GetString()!, c.GetProperty("currency").GetString()!);
    }

    [Fact]
    public async Task Fixed_rate_round_trip_converts_once_and_rounds_to_minor_units()
    {
        (await Convert(100m, "BGN", "EUR")).ShouldBe(("51.13", "EUR"));
        (await Convert(51.13m, "EUR", "BGN")).ShouldBe(("100.00", "BGN"));
        (await Convert(10m, "EUR", "BGN", "EUR-BGN")).Amount.ShouldBe("19.56");
    }

    [Fact]
    public async Task Negative_midpoints_round_symmetrically_with_positive_ones()
    {
        // 10 EUR x 7.53450 = 75.3450, exactly a midpoint at scale 2.
        (await Convert(10m, "EUR", "HRK")).Amount.ShouldBe("75.35");
        (await Convert(-10m, "EUR", "HRK")).Amount.ShouldBe("-75.35");
    }

    [Fact]
    public async Task A_pair_without_a_plan_or_with_a_mismatched_plan_is_refused()
    {
        await Should.ThrowAsync<DomainException>(() => Convert(1m, "USD", "EUR"));
        await Should.ThrowAsync<DomainException>(() => Convert(1m, "BGN", "EUR", "EUR-HRK"));
        await Should.ThrowAsync<DomainException>(() => Convert(1m, "EUR", "EUR"));
    }

    [Fact]
    public async Task Changeover_configuration_returns_the_plan_state_and_the_bound_keys()
    {
        var plan = ChangeoverPlans.ByCode("EUR-HRK")!;
        var one = await Service().ConfigurationAsync(plan.Id, TestContext.Current.CancellationToken);
        one.ActivationState!.Value.GetProperty("state").GetString().ShouldBe("ACTIVE");
        one.Values!.Value.GetProperty("cur.transaction").GetProperty("value").GetString().ShouldBe("EUR");
        var all = await Service().ConfigurationAsync(null, TestContext.Current.CancellationToken);
        all.ActivationState!.Value.GetArrayLength().ShouldBe(ChangeoverPlans.All.Count);
        await Should.ThrowAsync<DomainException>(() => Service().ConfigurationAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Currency_rule_serves_the_roles_rounding_and_rate_type()
    {
        var rule = (await Service().RuleAsync("GR-TEST", "booking", TestContext.Current.CancellationToken)).Rule!.Value;
        rule.GetProperty("roles").GetProperty("transaction").GetString().ShouldBe("EUR");
        rule.GetProperty("roles").GetProperty("group").GetString().ShouldBe("USD");
        rule.GetProperty("rateType").GetString().ShouldBe("REFERENCE");
        rule.GetProperty("rounding").GetProperty("mode").GetString().ShouldBe("HALF_UP");
        rule.GetProperty("failClosed").GetBoolean().ShouldBeFalse();
        var unknown = (await Service().RuleAsync("XX", "changeover", TestContext.Current.CancellationToken)).Rule!.Value;
        unknown.GetProperty("failClosed").GetBoolean().ShouldBeTrue();
        unknown.GetProperty("rateType").GetString().ShouldBe("FIXED");
    }
}
