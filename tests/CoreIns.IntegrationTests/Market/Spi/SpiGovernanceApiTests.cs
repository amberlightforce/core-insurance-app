using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.IntegrationTests.Market.Spi;

/// <summary>BO-MKT-09: SPI catalogue, maker-checker bind and suspend, and the fail-closed gate of a suspended TaxCalculator.</summary>
public sealed class SpiGovernanceApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Reason = "SPI change recorded by the integration test";
    private ApiHostFactory _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private async Task<(HttpStatusCode Status, JsonNode Body)> SendAsync(HttpMethod method, string path, string user, string role, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.Add(TestAuthHandler.RolesHeader, role);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(body);
        }

        using var response = await _client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!);
    }

    private Task<(HttpStatusCode Status, JsonNode Body)> PostAsync(string path, string user, object body) =>
        SendAsync(HttpMethod.Post, path, user, "Platform.ReleaseManager", body);

    private async Task<JsonNode> ItemAsync(string spi)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "/api/mkt/v1/spis/catalogue", "reader", "Staff.Underwriter");
        status.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        return body["spis"]!.AsArray().Single(i => i!["spi"]!.GetValue<string>() == spi)!;
    }

    private static string In(TimeSpan span) => DateTime.UtcNow.Add(span).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static TaxTreatmentRequest TreatmentRequest() => new()
    {
        LegalEntityId = Guid.Parse(ApiHostFactory.LegalEntityId),
        RiskJurisdiction = "GR",
        TaxPointDate = new DateOnly(2027, 1, 15),
        ChargeType = "PREM-MTPL",
        Category = TaxCategory.Tax,
        ChargeOrigin = ChargeOrigin.Pol,
        TransactionKind = TaxTransactionKind.NewBusiness,
        PolicyholderType = PolicyholderType.Consumer,
        BusinessBasis = "ESTABLISHMENT",
    };

    [Fact]
    public async Task Catalogue_lists_the_four_spi_kinds_with_the_bound_implementation()
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "/api/mkt/v1/spis/catalogue", "reader", "Staff.Underwriter");
        status.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        var spis = body["spis"]!.AsArray().Select(i => i!["spi"]!.GetValue<string>()).ToList();
        spis.ShouldBe(["IdValidator", "TaxCalculator", "FiscalDocumentChannel", "FriendlySettlementClearing"]);

        var tax = await ItemAsync("TaxCalculator");
        tax["implementation"]!.GetValue<string>().ShouldContain("MarketTaxCalculator");
        tax["packVersion"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        tax["axis"]!.GetValue<string>().ShouldBe("RISK_LOCATION");

        var (filtered, bound) = await SendAsync(HttpMethod.Get, "/api/mkt/v1/spis/catalogue?status=UNBOUND", "reader", "Staff.Underwriter");
        filtered.ShouldBe(HttpStatusCode.OK, bound.ToJsonString());
        bound["spis"]!.AsArray().Select(i => i!["status"]!.GetValue<string>()).ShouldAllBe(x => x == "UNBOUND");

        var (denied, _) = await SendAsync(HttpMethod.Get, "/api/mkt/v1/spis/catalogue", "reader", "Staff.Claims");
        denied.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Suspending_the_tax_calculator_needs_a_second_person_and_then_fails_the_caller_closed()
    {
        var expiry = In(TimeSpan.FromDays(1));

        var (shortReason, _) = await PostAsync("/api/mkt/v1/spis/suspend", "maker", new { spi = "TaxCalculator", reason = "too short", expiry });
        shortReason.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (past, _) = await PostAsync("/api/mkt/v1/spis/suspend", "maker", new { spi = "TaxCalculator", reason = Reason, expiry = In(TimeSpan.FromHours(-1)) });
        past.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (tooLong, _) = await PostAsync("/api/mkt/v1/spis/suspend", "maker", new { spi = "TaxCalculator", reason = Reason, expiry = In(TimeSpan.FromDays(40)) });
        tooLong.ShouldBe(HttpStatusCode.UnprocessableEntity);

        // Not live before it is approved.
        var (dry, dryBody) = await SendAsync(HttpMethod.Post, "/api/mkt/v1/spis/suspend?dryRun=true", "maker", "Platform.ReleaseManager", new { spi = "TaxCalculator", reason = Reason, expiry });
        dry.ShouldBe(HttpStatusCode.OK, dryBody.ToJsonString());
        (await ItemAsync("TaxCalculator"))["pending"]!.AsArray().Count.ShouldBe(0);

        var (requested, pending) = await PostAsync("/api/mkt/v1/spis/suspend", "maker", new { spi = "TaxCalculator", reason = Reason, expiry });
        requested.ShouldBe(HttpStatusCode.OK, pending.ToJsonString());
        pending["status"]!.GetValue<string>().ShouldBe("PENDING_APPROVAL");
        var id = pending["bindingId"]!.GetValue<string>();
        (await ItemAsync("TaxCalculator"))["status"]!.GetValue<string>().ShouldBe("BOUND");

        var (twice, _) = await PostAsync("/api/mkt/v1/spis/suspend", "other-maker", new { spi = "TaxCalculator", reason = Reason, expiry });
        twice.ShouldBe(HttpStatusCode.Conflict);
        var (self, _) = await PostAsync("/api/mkt/v1/spis/suspend", "maker", new { bindingId = id });
        self.ShouldBe(HttpStatusCode.Forbidden);
        var (unknown, _) = await PostAsync("/api/mkt/v1/spis/suspend", "checker", new { bindingId = Guid.NewGuid().ToString() });
        unknown.ShouldBe(HttpStatusCode.NotFound);

        var (confirmed, applied) = await PostAsync("/api/mkt/v1/spis/suspend", "checker", new { bindingId = id });
        confirmed.ShouldBe(HttpStatusCode.OK, applied.ToJsonString());
        applied["status"]!.GetValue<string>().ShouldBe("APPLIED");
        var (again, _) = await PostAsync("/api/mkt/v1/spis/suspend", "checker", new { bindingId = id });
        again.ShouldBe(HttpStatusCode.Conflict);

        var item = await ItemAsync("TaxCalculator");
        item["status"]!.GetValue<string>().ShouldBe("SUSPENDED");
        item["suspension"]!["bindingId"]!.GetValue<string>().ShouldBe(id);
        (await ItemAsync("IdValidator"))["status"]!.GetValue<string>().ShouldBe("BOUND");

        // The caller fails closed: no tax is calculated or treated while the SPI is suspended.
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<RequestContext>().LegalEntity = LegalEntityCode.Parse("GR-TEST");
        var calculator = scope.ServiceProvider.GetRequiredService<ITaxCalculator>();
        var failure = await Should.ThrowAsync<SpiException>(async () => await calculator.TreatmentAsync(TreatmentRequest(), Ct));
        failure.Error.Code.ShouldBe("SPI_SUSPENDED");
        failure.Category.ShouldBe(SpiErrorCategory.Unavailable);

        // A caller without a legal-entity context is not gated (documented hardening gap), and another entity would not be either.
        await using var other = _factory.Services.CreateAsyncScope();
        other.ServiceProvider.GetRequiredService<RequestContext>().LegalEntity = LegalEntityCode.Parse("GR-OTHER");
        var otherFailure = await Record.ExceptionAsync(async () => await other.ServiceProvider.GetRequiredService<ITaxCalculator>().TreatmentAsync(TreatmentRequest(), Ct));
        (otherFailure as SpiException)?.Error.Code.ShouldNotBe("SPI_SUSPENDED");
    }

    [Fact]
    public async Task Bind_is_maker_checker_and_only_accepts_an_implementation_of_the_pack_set()
    {
        var current = (await ItemAsync("IdValidator"))["implementation"]!.GetValue<string>();

        var (notInSet, _) = await PostAsync("/api/mkt/v1/spis/bind", "maker", new { spi = "IdValidator", implementation = "Evil.Plugin.Validator", reason = Reason });
        notInSet.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (noReason, _) = await PostAsync("/api/mkt/v1/spis/bind", "maker", new { spi = "IdValidator", implementation = current, reason = "short" });
        noReason.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (wrongRole, _) = await SendAsync(HttpMethod.Post, "/api/mkt/v1/spis/bind", "maker", "Staff.Underwriter", new { spi = "IdValidator", implementation = current, reason = Reason });
        wrongRole.ShouldBe(HttpStatusCode.Forbidden);

        var (requested, pending) = await PostAsync("/api/mkt/v1/spis/bind", "maker", new { spi = "IdValidator", implementation = current, reason = Reason });
        requested.ShouldBe(HttpStatusCode.OK, pending.ToJsonString());
        pending["status"]!.GetValue<string>().ShouldBe("PENDING_APPROVAL");
        pending["implementationHandle"]!.GetValue<string>().ShouldBe(current);
        var id = pending["bindingId"]!.GetValue<string>();
        (await ItemAsync("IdValidator"))["pending"]!.AsArray().Count.ShouldBe(1);

        var (self, _) = await PostAsync("/api/mkt/v1/spis/bind", "maker", new { bindingId = id });
        self.ShouldBe(HttpStatusCode.Forbidden);
        var (confirmed, applied) = await PostAsync("/api/mkt/v1/spis/bind", "checker", new { bindingId = id });
        confirmed.ShouldBe(HttpStatusCode.OK, applied.ToJsonString());
        applied["status"]!.GetValue<string>().ShouldBe("APPLIED");

        var item = await ItemAsync("IdValidator");
        item["implementation"]!.GetValue<string>().ShouldBe(current);
        item["pending"]!.AsArray().Count.ShouldBe(0);
    }
}
