using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace CoreIns.IntegrationTests.Work;

/// <summary>
/// BO-WRK-14: desktop, global search (role filtering, Greek folding, no free text, legal-entity isolation), palette by role and recent items.
/// </summary>
public sealed class GlobalSearchTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Uw = "Staff.Underwriter";
    private const string Claims = "Staff.ClaimsHandler";
    private const string Billing = "Staff.Billing";
    private const string Admin = "Platform.Admin";
    private const string Psr = "WRK-POL-NONPAY-PSR-EXCEPTION";

    private readonly ApiHostFactory _factory = new(database.AppConnectionString);
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client ??= _factory.CreateClient();

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task A_caller_is_only_offered_the_sources_they_may_read()
    {
        var uw = await KindsAsync("ab", Uw);
        uw.ShouldContain("POLICY");
        uw.ShouldNotContain("CLAIM");
        uw.ShouldNotContain("DOCUMENT");

        var claims = await KindsAsync("ab", Claims);
        claims.ShouldContain("CLAIM");
        claims.ShouldNotContain("QUOTE");
        claims.ShouldNotContain("DOCUMENT");

        var billing = await KindsAsync("ab", Billing);
        billing.ShouldContain("DOCUMENT");
        billing.ShouldNotContain("CLAIM");
        billing.ShouldNotContain("POLICY");

        (await KindsAsync("ab", Admin)).ShouldContain("DOCUMENT");
    }

    [Fact]
    public async Task Each_source_answers_and_a_context_limits_the_kinds()
    {
        var all = await SearchAsync("zz9", Admin, "root");
        all.Response.StatusCode.ShouldBe(HttpStatusCode.OK, all.Body?.ToJsonString());
        all.Body!["groupedResults"]!.AsArray().ShouldAllBe(g => g!["available"]!.GetValue<bool>());
        var only = await KindsAsync("zz9", Admin, context: "document, policy");
        only.OrderBy(k => k).ToList().ShouldBe(["DOCUMENT", "POLICY"]);
    }

    [Fact]
    public async Task Notes_are_found_with_greek_folding_but_the_hit_never_carries_the_text_and_another_legal_entity_stays_out()
    {
        var token = "qx" + Guid.NewGuid().ToString("N")[..10];
        var obj = $"POL/Policy/{Guid.NewGuid()}";
        var created = await SendAsync(HttpMethod.Post, "/api/wrk/v1/notes", new { objectRef = obj, body = $"Ο κ. Παπαδόπουλος, ΑΦΜ 123456789, ΖΉΤΗΜΑ {token}", visibility = "STAFF" }, Uw, "ann");
        created.Response.StatusCode.ShouldBe(HttpStatusCode.OK, created.Body?.ToJsonString());
        var noteId = created.Body!["note"]!["id"]!.GetValue<string>();
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await dataSource.CreateCommand(
            $"""
            INSERT INTO wrk.note (note_id, legal_entity_id, object_module, object_type, object_id, visibility, body, search_key, current_version, created_by, created_at, updated_at, record_version)
            SELECT gen_random_uuid(), gen_random_uuid(), object_module, object_type, object_id, visibility, body, search_key, 1, created_by, created_at, updated_at, 1
              FROM wrk.note WHERE note_id = '{noteId}'
            """).ExecuteNonQueryAsync(Ct);

        // Upper case, no accents: still found, and exactly once (the copy in another legal entity is not offered).
        var found = await SearchAsync($"ΖΗΤΗΜΑ {token}", Uw, "bob", context: "NOTE");
        found.Response.StatusCode.ShouldBe(HttpStatusCode.OK, found.Body?.ToJsonString());
        var items = found.Body!["groupedResults"]!.AsArray().Single()!["items"]!.AsArray();
        items.Count.ShouldBe(1);
        items[0]!["id"]!.GetValue<string>().ShouldBe(noteId);
        items[0]!["objectRef"]!.GetValue<string>().ShouldBe(obj);
        var json = found.Body.ToJsonString();
        json.ShouldNotContain("123456789");
        json.ShouldNotContain("Παπαδόπουλος");
        ((long)(await dataSource.CreateCommand($"SELECT count(*) FROM wrk.note WHERE body LIKE '%{token}%'").ExecuteScalarAsync(Ct))!).ShouldBe(2);
    }

    [Fact]
    public async Task An_activity_is_found_by_number_and_a_short_or_bad_query_is_refused()
    {
        var created = await SendAsync(HttpMethod.Post, "/api/wrk/v1/activities", new
        {
            patternCode = Psr,
            raisingModule = "POL",
            primaryObject = new { module = "POL", type = "Case", id = Guid.NewGuid().ToString() },
        }, Admin, "root");
        created.Response.StatusCode.ShouldBe(HttpStatusCode.OK, created.Body?.ToJsonString());
        var number = created.Body!["number"]!.GetValue<string>();
        var found = await SearchAsync(number, Admin, "root", context: "ACTIVITY");
        found.Body!["groupedResults"]!.AsArray().Single()!["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>()).ShouldContain(number);

        (await SearchAsync("a", Admin, "root")).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await SearchAsync(new string('x', 201), Admin, "root")).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/wrk/v1/search/global", new { query = "abc", limitPerSource = 99 }, Admin, "root")).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/wrk/v1/search/global", new { query = "abc" }, "Customer.Portal", "x")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_palette_lists_what_the_roles_may_use_and_filters_by_folded_text()
    {
        var uw = await PaletteAsync(null, Uw);
        uw.ShouldContain("pol.policies");
        uw.ShouldNotContain("clm.claims");
        uw.ShouldNotContain("doc.documents");
        (await PaletteAsync(null, Claims)).ShouldContain("clm.claims");
        (await PaletteAsync("ΣΥΜΒΟΛΑΙΑ", Uw)).ShouldBe(["pol.policies"]);
        (await PaletteAsync("nothing-like-this", Uw)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Recent_items_are_per_user_newest_first_and_hide_modules_the_caller_may_no_longer_read()
    {
        var a = $"POL/Policy/{Guid.NewGuid()}";
        var b = $"POL/Policy/{Guid.NewGuid()}";
        foreach (var obj in new[] { a, b, a })
        {
            (await SendAsync(HttpMethod.Post, "/api/wrk/v1/recent-items/record", new { objectRef = obj, label = "POL-1" }, Uw, "ann")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var list = await SendAsync(HttpMethod.Get, "/api/wrk/v1/recent-items", null, Uw, "ann");
        list.Response.StatusCode.ShouldBe(HttpStatusCode.OK, list.Body?.ToJsonString());
        var refs = list.Body!["groupedResults"]!.AsArray().Select(i => i!["objectRef"]!.GetValue<string>()).ToList();
        refs.Take(2).ToList().ShouldBe([a, b]); // viewing a again moved it to the top, no duplicate
        refs.Count(r => r == a).ShouldBe(1);
        (await SendAsync(HttpMethod.Get, "/api/wrk/v1/recent-items", null, Uw, "bob")).Body!["groupedResults"]!.AsArray().ShouldBeEmpty();

        var claim = $"CLM/Claim/{Guid.NewGuid()}";
        await SendAsync(HttpMethod.Post, "/api/wrk/v1/recent-items/record", new { objectRef = claim }, Claims, "cat");
        (await SendAsync(HttpMethod.Get, "/api/wrk/v1/recent-items", null, Claims, "cat")).Body!["groupedResults"]!.AsArray().Select(i => i!["objectRef"]!.GetValue<string>()).ShouldContain(claim);
        (await SendAsync(HttpMethod.Get, "/api/wrk/v1/recent-items", null, Uw, "cat")).Body!["groupedResults"]!.AsArray().Select(i => i!["objectRef"]!.GetValue<string>()).ShouldNotContain(claim);

        (await SendAsync(HttpMethod.Post, "/api/wrk/v1/recent-items/record", new { objectRef = "nonsense" }, Uw, "ann")).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/wrk/v1/recent-items/record", new { objectRef = a, label = new string('x', 81) }, Uw, "ann")).Response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_desktop_counts_my_work_and_shows_recent_items()
    {
        var obj = $"POL/Policy/{Guid.NewGuid()}";
        await SendAsync(HttpMethod.Post, "/api/wrk/v1/recent-items/record", new { objectRef = obj, label = "POL-7" }, Uw, "dora");
        var desktop = await SendAsync(HttpMethod.Get, "/api/wrk/v1/desktop/get", null, Uw, "dora");
        desktop.Response.StatusCode.ShouldBe(HttpStatusCode.OK, desktop.Body?.ToJsonString());
        desktop.Body!["counters"]!["myOpen"]!.GetValue<int>().ShouldBe(0);
        desktop.Body["counters"]!["queueUnassigned"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(0);
        desktop.Body["widgets"]!["recent"]!.AsArray().Select(i => i!["objectRef"]!.GetValue<string>()).ShouldContain(obj);
        desktop.Body["widgets"]!["dueSoon"]!.AsArray().ShouldBeEmpty();
        (await SendAsync(HttpMethod.Get, "/api/wrk/v1/desktop/get", null, "Customer.Portal", "x")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private async Task<List<string>> KindsAsync(string query, string roles, string? context = null)
    {
        var result = await SearchAsync(query, roles, "u", context: context);
        result.Response.StatusCode.ShouldBe(HttpStatusCode.OK, result.Body?.ToJsonString());
        return [.. result.Body!["groupedResults"]!.AsArray().Select(g => g!["kind"]!.GetValue<string>())];
    }

    private async Task<List<string>> PaletteAsync(string? q, string roles)
    {
        var result = await SendAsync(HttpMethod.Get, "/api/wrk/v1/palette/query" + (q is null ? string.Empty : $"?q={Uri.EscapeDataString(q)}"), null, roles, "u");
        result.Response.StatusCode.ShouldBe(HttpStatusCode.OK, result.Body?.ToJsonString());
        return [.. result.Body!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<string>())];
    }

    private Task<(HttpResponseMessage Response, JsonNode? Body)> SearchAsync(string query, string roles, string user = "u", string? context = null) =>
        SendAsync(HttpMethod.Post, "/api/wrk/v1/search/global", new { query, context }, roles, user);

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body, string roles, string user)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (path.EndsWith("/notes", StringComparison.Ordinal) || path.EndsWith("/record", StringComparison.Ordinal) || path.EndsWith("/activities", StringComparison.Ordinal))
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }
}
