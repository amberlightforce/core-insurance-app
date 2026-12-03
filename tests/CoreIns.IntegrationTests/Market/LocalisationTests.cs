using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Domain;
using CoreIns.Modules.Market.Services;

namespace CoreIns.IntegrationTests.Market;

/// <summary>BO-MKT-07: UI bundles, formatting, language rules, UI language, translation gate and the maker-checker terminology base.</summary>
public sealed class LocalisationTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly string[] ElOnly = ["el"];
    private static readonly string[] Mixed = ["fr-FR", "en-US", "el"];
    private static readonly string[] German = ["de"];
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

    private Task<(HttpStatusCode Status, JsonNode Body)> GetAsync(string path) => SendAsync(HttpMethod.Get, path, "reader", "Staff.Underwriter");

    private Task<(HttpStatusCode Status, JsonNode Body)> PostAsync(string path, string user, string role, object body) => SendAsync(HttpMethod.Post, path, user, role, body);

    [Fact]
    public async Task Greek_upper_casing_drops_accents_and_search_keys_ignore_case_and_accents()
    {
        var (status, body) = await GetAsync($"/api/mkt/v1/l10n/case-map?language=el&mode=UPPER&text={Uri.EscapeDataString("Άξια ιδιοκτησία")}");
        status.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        body["mappedText"]!.GetValue<string>().ShouldBe("ΑΞΙΑ ΙΔΙΟΚΤΗΣΙΑ");
        body["ruleVersion"]!.GetValue<string>().ShouldNotBeNullOrEmpty();

        var (lower, lowerBody) = await GetAsync($"/api/mkt/v1/l10n/case-map?language=el&mode=LOWER&text={Uri.EscapeDataString("ΟΔΟΣ")}");
        lower.ShouldBe(HttpStatusCode.OK);
        lowerBody["mappedText"]!.GetValue<string>().ShouldStartWith("οδο");

        var (_, a) = await GetAsync($"/api/mkt/v1/l10n/search-keys?language=el&text={Uri.EscapeDataString("Παπαδόπουλος")}");
        var (_, b) = await GetAsync($"/api/mkt/v1/l10n/search-keys?language=el&text={Uri.EscapeDataString("ΠΑΠΑΔΟΠΟΥΛΟΣ")}");
        var keysA = a["normalisedKeys"]!.AsArray().Select(k => k!.GetValue<string>()).ToList();
        var keysB = b["normalisedKeys"]!.AsArray().Select(k => k!.GetValue<string>()).ToList();
        keysA.ShouldNotBeEmpty();
        keysA.ShouldBe(keysB);

        var (unsupported, _) = await GetAsync("/api/mkt/v1/l10n/case-map?language=fr&mode=UPPER&text=a");
        unsupported.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (badMode, _) = await GetAsync("/api/mkt/v1/l10n/case-map?language=el&mode=SIDEWAYS&text=a");
        badMode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var (denied, _) = await SendAsync(HttpMethod.Get, "/api/mkt/v1/l10n/case-map?language=el&mode=UPPER&text=a", "x", "Nobody");
        denied.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Bundle_serves_the_web_messages_in_both_languages_and_honours_the_version()
    {
        var (status, el) = await GetAsync("/api/mkt/v1/l10n/bundle?language=el&namespace=shell");
        status.ShouldBe(HttpStatusCode.OK, el.ToJsonString());
        el["namespaces"]!["shell"]!["nav.home"]!.GetValue<string>().ShouldBe("Αρχική");
        var (_, en) = await GetAsync("/api/mkt/v1/l10n/bundle?language=en&namespace=shell");
        en["namespaces"]!["shell"]!["nav.home"]!.GetValue<string>().ShouldNotBe("Αρχική");

        var (_, all) = await GetAsync("/api/mkt/v1/l10n/bundle?language=el");
        var names = all["namespaces"]!.AsObject().Select(n => n.Key).ToList();
        names.ShouldContain("common");
        names.ShouldContain("ds");
        names.ShouldContain("billing");
        var version = all["version"]!.GetValue<string>();

        var (same, notModified) = await GetAsync($"/api/mkt/v1/l10n/bundle?language=el&version={version}");
        same.ShouldBe(HttpStatusCode.OK);
        notModified["notModified"]!.GetValue<bool>().ShouldBeTrue();
        notModified["namespaces"].ShouldBeNull();

        (await GetAsync("/api/mkt/v1/l10n/bundle?language=fr")).Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await GetAsync("/api/mkt/v1/l10n/bundle?language=el&namespace=nope")).Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Format_follows_the_region_format_not_the_language()
    {
        async Task<string> Fmt(string query)
        {
            var (status, body) = await GetAsync("/api/mkt/v1/l10n/format?" + query);
            status.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
            return body["formattedString"]!.GetValue<string>();
        }

        (await Fmt("kind=NUMBER&value=1234567.5&language=el")).ShouldBe("1.234.567,5");
        (await Fmt("kind=NUMBER&value=-1234.5&language=en")).ShouldBe("-1,234.5");
        (await Fmt("kind=NUMBER&value=1234.5&language=en&regionFormat=GR")).ShouldBe("1.234,5");
        (await Fmt("kind=MONEY&value=1234.5&currency=EUR&language=el")).ShouldBe("1.234,50 €");
        (await Fmt("kind=MONEY&value=1234.5&currency=EUR&language=en")).ShouldBe("€1,234.50");
        (await Fmt("kind=PERCENT&value=0.24&language=el")).ShouldBe("24%");
        (await Fmt("kind=DATE&value=2027-03-05&language=el")).ShouldBe("05/03/2027");
        (await GetAsync("/api/mkt/v1/l10n/format?kind=MONEY&value=1&language=el")).Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await GetAsync("/api/mkt/v1/l10n/format?kind=NUMBER&value=abc&language=el")).Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Ui_language_follows_profile_device_browser_then_entity_default()
    {
        async Task<(string Language, string Source)> Resolve(object body)
        {
            var (status, result) = await PostAsync("/api/mkt/v1/l10n-ui-languages/resolve", "reader", "Staff.Underwriter", body);
            status.ShouldBe(HttpStatusCode.OK, result.ToJsonString());
            result["allowedLanguages"]!.AsArray().Select(l => l!.GetValue<string>()).ShouldBe(["el", "en"]);
            return (result["language"]!.GetValue<string>(), result["source"]!.GetValue<string>());
        }

        (await Resolve(new { profileLanguage = "en", deviceChoice = "el", browserLanguages = ElOnly })).ShouldBe(("en", "PROFILE"));
        (await Resolve(new { profileLanguage = "fr", deviceChoice = "en", browserLanguages = ElOnly })).ShouldBe(("en", "DEVICE"));
        (await Resolve(new { browserLanguages = Mixed })).ShouldBe(("en", "BROWSER"));
        (await Resolve(new { browserLanguages = German })).ShouldBe(("el", "ENTITY_DEFAULT"));
        (await PostAsync("/api/mkt/v1/l10n-ui-languages/resolve", "reader", "Staff.Underwriter", new { legalEntity = "ZZ-NONE" })).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Gate_passes_for_the_shipped_bundles_and_fails_on_an_unknown_namespace()
    {
        var (status, pass) = await PostAsync("/api/mkt/v1/translations/gate", "rm", "Platform.ReleaseManager", new { version = "1.0.0", buildId = "b1" });
        status.ShouldBe(HttpStatusCode.OK, pass.ToJsonString());
        pass["result"]!.GetValue<string>().ShouldBe("PASS", pass["failures"]!.ToJsonString());
        pass["bundleVersions"]!.AsArray().Count.ShouldBe(2);
        pass["evidenceRef"]!.GetValue<string>().ShouldStartWith("l10n-gate:");

        var (_, unknown) = await PostAsync("/api/mkt/v1/translations/gate", "rm", "Platform.ReleaseManager", new { module = "nope" });
        unknown["result"]!.GetValue<string>().ShouldBe("FAIL");
        unknown["failures"]![0]!["reason"]!.GetValue<string>().ShouldBe("UNKNOWN_NAMESPACE");
    }

    [Fact]
    public async Task Gate_fails_when_a_key_is_missing_in_one_language_or_empty()
    {
        var bundles = new UiBundles(
        [
            ("modules/demo/i18n/el/demo.json", """{"a":"Α","b":{"c":"Γ"},"d":""}"""),
            ("modules/demo/i18n/en/demo.json", """{"a":"A","d":"D"}"""),
        ]);
        var service = new MarketL10nService(null!, bundles, [], [], null!, null!);
        var result = await service.GateAsync(new TranslationGateRequest { Module = "demo" });
        result.Result.ShouldBe(TranslationGateResponse.ResultValue.Fail);
        result.Failures.ShouldContain(f => f.Key == "b.c" && f.Language == "en" && f.Reason == TranslationGateFailure.ReasonValue.Missing);
        result.Failures.ShouldContain(f => f.Key == "d" && f.Language == "el" && f.Reason == TranslationGateFailure.ReasonValue.Empty);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Terminology_needs_a_second_approver_and_reaches_the_bundle_once_approved()
    {
        var term = "Excess-" + Guid.NewGuid().ToString("N")[..8];
        var renderings = new Dictionary<string, string> { ["el"] = "Απαλλαγή", ["en"] = "Deductible" };

        (await PostAsync("/api/mkt/v1/terminology/propose", "maker", "Platform.ReleaseManager", new { term, renderings = new { el = "Μόνο" } })).Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (dry, dryBody) = await SendAsync(HttpMethod.Post, "/api/mkt/v1/terminology/propose?dryRun=true", "maker", "Platform.ReleaseManager", new { term, renderings });
        dry.ShouldBe(HttpStatusCode.OK, dryBody.ToJsonString());
        var (_, none) = await SendAsync(HttpMethod.Get, $"/api/mkt/v1/terminology?term={Uri.EscapeDataString(term)}", "rm", "Platform.ReleaseManager");
        none["items"]!.AsArray().Count.ShouldBe(0);

        var (status, proposed) = await PostAsync("/api/mkt/v1/terminology/propose", "maker", "Platform.ReleaseManager", new { term, renderings });
        status.ShouldBe(HttpStatusCode.OK, proposed.ToJsonString());
        var id = proposed["entry"]!["entryId"]!.GetValue<string>();
        proposed["entry"]!["status"]!.GetValue<string>().ShouldBe("PENDING_APPROVAL");

        (await PostAsync("/api/mkt/v1/terminology/propose", "other", "Platform.ReleaseManager", new { term = term.ToUpperInvariant(), renderings })).Status.ShouldBe(HttpStatusCode.Conflict);

        // Not in the bundle while pending; the proposer (even with the approver role) cannot decide it.
        var (_, before) = await GetAsync("/api/mkt/v1/l10n/bundle?language=el&namespace=terminology");
        before["namespaces"]?["terminology"]?[term].ShouldBeNull();
        (await PostAsync("/api/mkt/v1/terminology/approve", "maker", "Platform.DesignAuthority", new { entryId = id, decision = "APPROVE" })).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync("/api/mkt/v1/terminology/approve", "maker", "Platform.ReleaseManager", new { entryId = id, decision = "APPROVE" })).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync("/api/mkt/v1/terminology/approve", "checker", "Platform.DesignAuthority", new { entryId = Guid.NewGuid(), decision = "APPROVE" })).Status.ShouldBe(HttpStatusCode.NotFound);

        var (approved, decided) = await PostAsync("/api/mkt/v1/terminology/approve", "checker", "Platform.DesignAuthority", new { entryId = id, decision = "APPROVE" });
        approved.ShouldBe(HttpStatusCode.OK, decided.ToJsonString());
        decided["entry"]!["status"]!.GetValue<string>().ShouldBe("APPROVED");
        (await PostAsync("/api/mkt/v1/terminology/approve", "checker", "Platform.DesignAuthority", new { entryId = id, decision = "APPROVE" })).Status.ShouldBe(HttpStatusCode.Conflict);

        var (_, el) = await GetAsync("/api/mkt/v1/l10n/bundle?language=el&namespace=terminology");
        el["namespaces"]!["terminology"]![term]!.GetValue<string>().ShouldBe("Απαλλαγή");
        var (_, en) = await GetAsync("/api/mkt/v1/l10n/bundle?language=en&namespace=terminology");
        en["namespaces"]!["terminology"]![term]!.GetValue<string>().ShouldBe("Deductible");

        // A new version supersedes the old one once approved; a rejected one changes nothing.
        var (_, v2) = await PostAsync("/api/mkt/v1/terminology/propose", "maker", "Platform.ReleaseManager", new { term, renderings = new { el = "Απαλλαγή (νέα)", en = "Excess" } });
        v2["entry"]!["version"]!.GetValue<int>().ShouldBe(2);
        var id2 = v2["entry"]!["entryId"]!.GetValue<string>();
        var (_, rejected) = await PostAsync("/api/mkt/v1/terminology/approve", "checker", "Platform.DesignAuthority", new { entryId = id2, decision = "REJECT" });
        rejected["entry"]!["status"]!.GetValue<string>().ShouldBe("REJECTED");
        var (_, v3) = await PostAsync("/api/mkt/v1/terminology/propose", "maker", "Platform.ReleaseManager", new { term, renderings = new { el = "Απαλλαγή 3", en = "Excess" } });
        await PostAsync("/api/mkt/v1/terminology/approve", "checker", "Platform.DesignAuthority", new { entryId = v3["entry"]!["entryId"]!.GetValue<string>(), decision = "APPROVE" });

        var (_, listed) = await SendAsync(HttpMethod.Get, $"/api/mkt/v1/terminology?term={Uri.EscapeDataString(term)}", "rm", "Platform.ReleaseManager");
        listed["items"]!.AsArray().Select(i => i!["status"]!.GetValue<string>()).Order().ShouldBe(["APPROVED", "REJECTED", "SUPERSEDED"]);
        var (_, current) = await GetAsync("/api/mkt/v1/l10n/bundle?language=el&namespace=terminology");
        current["namespaces"]!["terminology"]![term]!.GetValue<string>().ShouldBe("Απαλλαγή 3");
    }
}
