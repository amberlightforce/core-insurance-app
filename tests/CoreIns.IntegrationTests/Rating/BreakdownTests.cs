using System.Net;
using System.Text.Json.Nodes;
using CoreIns.Modules.Rating.Contracts;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.Testing.Contracts.Fakes.Market;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using static CoreIns.IntegrationTests.Party.PartyApi;
using static CoreIns.IntegrationTests.Rating.RatingTestSupport;

namespace CoreIns.IntegrationTests.Rating;

/// <summary>BO-RAT-03: customer breakdown and change explanation over stored worksheets (REQ-RAT-008, REQ-RAT-236). Rates are illustrative test data.</summary>
public sealed class BreakdownTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private ApiHostFactory _baseFactory = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _baseFactory = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { [ClockConfiguration.ModeKey] = "Shiftable" });
        _factory = WithMarket(_baseFactory, MarketFake());
        _client = _factory.CreateClient();
        ((ShiftableClock)_factory.Services.GetRequiredService<IClock>()).Freeze(Instant.Parse("2026-11-02T09:00:00Z"));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _baseFactory.DisposeAsync();
    }

    private async Task<string> RateAsync(RateRateRequest request)
    {
        await using var scope = Scope(_factory.Services);
        var response = await scope.ServiceProvider.GetRequiredService<IRatingRateService>().RateAsync(request, Ct);
        return response.WorksheetId!.Value.ToString();
    }

    private async Task<JsonNode?> BodyAsync(string url)
    {
        var (response, body) = await SendAsync(_client, HttpMethod.Get, url);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body;
    }

    // REQ-RAT-008: the breakdown adds up to the worksheet.
    [Fact]
    public async Task Breakdown_total_equals_the_worksheet_total_and_groups_by_coverage()
    {
        var id = await RateAsync(RateRequest(RiskTree(value: "14100.00"), quoteId: Guid.CreateVersion7()));
        var worksheet = (await SendAsync(_client, HttpMethod.Get, $"/api/rat/v1/worksheets/{id}")).Body!["worksheet"]!;

        var body = await BodyAsync($"/api/rat/v1/breakdowns/{id}");

        body.Text("totals.amounts.gross").ShouldBe(worksheet["totals"]!["gross"]!.GetValue<string>());
        body.Text("totals.amounts.reconciled").ShouldBe("true");
        var groups = body!["groupedLines"]!.AsArray();
        groups.Count.ShouldBe(3);
        groups.Sum(g => decimal.Parse(g!["total"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture))
            .ShouldBe(decimal.Parse(worksheet["totals"]!["gross"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        groups.Select(g => g!["coverageCode"]!.GetValue<string>()).ShouldBe(["MTPL", "OWN-DAMAGE", "WINDSCREEN"], ignoreOrder: true);
        body!["factorCategories"]!["factors"]!.AsArray().Select(f => f!["step"]!.GetValue<string>()).ShouldContain("DRIVER_AGE");
        body!["factorCategories"]!["taxes"]!.AsArray().Count.ShouldBeGreaterThan(0);
        // customers do not see the steps, intermediaries do
        groups[0]!["steps"].ShouldBeNull();
        var intermediary = await BodyAsync($"/api/rat/v1/breakdowns/{id}?audience=intermediary&language=el");
        intermediary!["groupedLines"]![0]!["steps"]!.AsArray().Count.ShouldBeGreaterThan(1);
        intermediary!["groupedLines"]![0]!["label"]!.GetValue<string>().ShouldNotBe(groups[0]!["label"]!.GetValue<string>());
    }

    [Fact]
    public async Task Breakdown_of_an_unknown_worksheet_is_not_found()
    {
        (await SendAsync(_client, HttpMethod.Get, $"/api/rat/v1/breakdowns/{new string('e', 64)}")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // REQ-RAT-236: a changed driver age is explained by the DRIVER_AGE step; the effects sum to the change.
    [Fact]
    public async Task Change_explanation_points_a_changed_driver_age_to_the_driver_age_step()
    {
        var quote = Guid.CreateVersion7();
        var before = await RateAsync(RateRequest(RiskTree(value: "14200.00", birthDate: "1985-06-15"), quoteId: quote));
        var after = await RateAsync(RateRequest(RiskTree(value: "14200.00", birthDate: "2003-06-15"), quoteId: quote));

        var body = await BodyAsync($"/api/rat/v1/change-explanations/get?worksheetBefore={before}&worksheetAfter={after}");

        var view = body!["effectsSummingChange"]!;
        view["summary"]!["effectsSumToPremiumChange"]!.GetValue<bool>().ShouldBeTrue();
        view["summary"]!["grossReconciled"]!.GetValue<bool>().ShouldBeTrue();
        decimal.Parse(view["summary"]!["premiumChange"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0m);
        var effects = view["effects"]!.AsArray();
        effects.Select(e => e!["step"]!.GetValue<string>()).ShouldContain("DRIVER_AGE");
        var driver = effects.Single(e => e!["step"]!.GetValue<string>() == "DRIVER_AGE")!;
        driver["valueBefore"]!.GetValue<string>().ShouldNotBe(driver["valueAfter"]!.GetValue<string>());
        view["inputChanges"]!.AsArray().Select(c => c!["path"]!.GetValue<string>()).ShouldContain(p => p.Contains("driver", StringComparison.OrdinalIgnoreCase));
        view["effects"]!.AsArray().Select(e => e!["step"]!.GetValue<string>()).ShouldNotContain("VEHICLE_AGE");
    }

    [Fact]
    public async Task Change_explanation_refuses_worksheets_of_different_jobs_and_unknown_worksheets()
    {
        var a = await RateAsync(RateRequest(RiskTree(value: "14300.00"), quoteId: Guid.CreateVersion7()));
        var b = await RateAsync(RateRequest(RiskTree(value: "14400.00"), quoteId: Guid.CreateVersion7()));

        var (different, _) = await SendAsync(_client, HttpMethod.Get, $"/api/rat/v1/change-explanations/get?worksheetBefore={a}&worksheetAfter={b}");
        var (unknown, _) = await SendAsync(_client, HttpMethod.Get, $"/api/rat/v1/change-explanations/get?worksheetBefore={a}&worksheetAfter={new string('e', 64)}");

        different.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
