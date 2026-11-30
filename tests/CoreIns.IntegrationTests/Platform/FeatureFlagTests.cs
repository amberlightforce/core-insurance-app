using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace CoreIns.IntegrationTests.Platform;

/// <summary>BO-PLT-10: feature flags by legal entity and role, and the fail-closed AI input allow-list, through the real Host.</summary>
public sealed class FeatureFlagTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Admin = "Platform.Admin";
    private ApiHostFactory _a = null!;
    private ApiHostFactory _b = null!;
    private HttpClient _clientA = null!;
    private HttpClient _clientB = null!;

    public ValueTask InitializeAsync()
    {
        _a = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Stamp:LegalEntity"] = "GR-LEA" });
        _b = new ApiHostFactory(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Stamp:LegalEntity"] = "GR-LEB" });
        _clientA = _a.CreateClient();
        _clientB = _b.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _clientA.Dispose();
        _clientB.Dispose();
        await _a.DisposeAsync();
        await _b.DisposeAsync();
    }

    private static string NewFlag() => $"tst.flag.{Guid.NewGuid():N}";

    private static async Task<(HttpResponseMessage Response, JsonNode? Body)> PostAsync(HttpClient client, string path, object body, string roles = Admin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, "flag-admin");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(body);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private static async Task<(bool State, string? Reason)> EvaluateAsync(HttpClient client, string flag, string? role = null)
    {
        object body = role is null ? new { flag } : new { flag, context = new { role } };
        var (response, json) = await PostAsync(client, "/api/plt/v1/feature-flags/evaluate", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, json?.ToJsonString());
        return (json!["state"]!.GetValue<bool>(), json["reason"]?.GetValue<string>());
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task A_flag_can_be_off_for_one_legal_entity_and_on_for_another()
    {
        var flag = NewFlag();
        (await EvaluateAsync(_clientA, flag)).ShouldBe((false, "NOT_CONFIGURED"));

        (await PostAsync(_clientA, "/api/plt/v1/feature-flags/set", new { flag, legalEntity = "GR-LEA", value = false })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostAsync(_clientA, "/api/plt/v1/feature-flags/set", new { flag, legalEntity = "GR-LEB", value = true })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await EvaluateAsync(_clientA, flag)).State.ShouldBeFalse();
        (await EvaluateAsync(_clientB, flag)).State.ShouldBeTrue();
    }

    [Fact]
    public async Task The_most_specific_row_wins_and_a_role_row_applies_only_to_that_role()
    {
        var flag = NewFlag();
        await SetAsync(flag, null, null, false);
        await SetAsync(flag, null, "Staff.Billing", true);
        await SetAsync(flag, "GR-LEA", "Staff.Billing", false);

        (await EvaluateAsync(_clientB, flag)).State.ShouldBeFalse();
        (await EvaluateAsync(_clientB, flag, "Staff.Billing")).State.ShouldBeTrue();
        (await EvaluateAsync(_clientB, flag, "Staff.Finance")).State.ShouldBeFalse();
        (await EvaluateAsync(_clientA, flag, "Staff.Billing")).State.ShouldBeFalse();
    }

    [Fact]
    public async Task Setting_a_flag_is_audited_and_published_once_and_an_unchanged_value_does_nothing()
    {
        var flag = NewFlag();
        await SetAsync(flag, "GR-LEA", null, true);
        var (response, body) = await PostAsync(_clientA, "/api/plt/v1/feature-flags/set", new { flag, legalEntity = "GR-LEA", value = true });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["changed"]!.GetValue<bool>().ShouldBeFalse();
        await SetAsync(flag, "GR-LEA", null, false);

        (await ScalarAsync<long>($"SELECT count(*) FROM plt.audit_event WHERE operation = 'plt.FeatureFlag.set' AND object_id = '{flag}'")).ShouldBeGreaterThanOrEqualTo(2);
        (await ScalarAsync<long>($"SELECT count(*) FROM plt.outbox_message WHERE event_type = 'FeatureFlagChanged' AND payload->>'flagKey' = '{flag}'")).ShouldBe(2);
        (await ScalarAsync<long>($"SELECT version FROM plt.feature_flag WHERE flag_key = '{flag}'")).ShouldBe(2);
    }

    [Fact]
    public async Task Only_administrators_set_flags_and_AI_features_are_not_flaggable()
    {
        var flag = NewFlag();
        (await PostAsync(_clientA, "/api/plt/v1/feature-flags/set", new { flag, value = true }, "Staff.Billing")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var (response, body) = await PostAsync(_clientA, "/api/plt/v1/feature-flags/set", new { flag = "AI-CLM-01", value = true });
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent, body?.ToJsonString());
        body!["code"]!.GetValue<string>().ShouldBe("PLT-ERR-CONTROL-NOT-FLAGGABLE");
        (await PostAsync(_clientA, "/api/plt/v1/feature-flags/set", new { flag = "bad flag!", value = true })).Response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_extra_AI_input_field_is_rejected_and_an_unlisted_feature_accepts_no_input()
    {
        var (extra, extraBody) = await PostAsync(_clientA, "/api/plt/v1/ai/invoke", new { featureId = "AI-CLM-01", inputs = new { text = "hello", ssn = "123" } });
        extra.StatusCode.ShouldBe(HttpStatusCode.BadRequest, extraBody?.ToJsonString());

        var (unlisted, unlistedBody) = await PostAsync(_clientA, "/api/plt/v1/ai/invoke", new { featureId = "AI-ZZZ-77", inputs = new { text = "hello" } });
        unlisted.StatusCode.ShouldBe(HttpStatusCode.BadRequest, unlistedBody?.ToJsonString());
    }

    private async Task SetAsync(string flag, string? legalEntity, string? role, bool value)
    {
        var (response, body) = await PostAsync(_clientA, "/api/plt/v1/feature-flags/set", new { flag, legalEntity, role, value });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
    }
}
