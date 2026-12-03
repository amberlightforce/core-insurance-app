using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Migration;

/// <summary>BO-MIG-16: the cross-system enquiry shows a masked, read-only legacy view for legacy-mastered objects and degrades when the legacy read fails.</summary>
public sealed class MigrationLegacyEnquiryTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Roles = "Platform.Admin,Staff.MigrationManager";
    private ApiHostFactory? _root;
    private HttpClient? _client;

    private HttpClient Client => _client ??= (_root = new ApiHostFactory(database.AppConnectionString)).CreateClient();

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_root is not null)
        {
            await _root.DisposeAsync();
        }
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body = null, string roles = Roles)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        request.Headers.Add(TestAuthHandler.UserHeader, "alice");
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private async Task<long> AuditCountAsync(string policyKey)
    {
        await using var connection = new NpgsqlConnection(database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM plt.audit_event WHERE operation = 'mig.Enquiry.get' AND business_keys::jsonb ->> 'policyKey' = @k", connection);
        command.Parameters.AddWithValue("k", policyKey);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task Legacy_mastered_policy_returns_a_masked_legacy_summary_and_is_audited()
    {
        var policy = $"LEG-{Guid.NewGuid():N}";
        var (response, body) = await SendAsync(HttpMethod.Get, $"/api/mig/v1/enquiries/get?policyKey={policy}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["degraded"]!.GetValue<bool>().ShouldBeFalse();
        body["summaryMasterMarks"]![0].Text("master").ShouldBe("NONE");
        var summary = body["legacySummaries"]!.AsArray().Single();
        summary.Text("objectType").ShouldBe("Policy");
        summary.Text("sourceSystem").ShouldBe("LEGACY-STUB");
        summary.Text("status").ShouldBe("IN_FORCE");
        summary.Text("holderMasked").ShouldBe("M**** P******");
        summary!.ToJsonString().ShouldNotContain("Papadopoulou");
        (await AuditCountAsync(policy)).ShouldBe(1);
    }

    [Fact]
    public async Task Core_mastered_policy_returns_the_core_mark_without_a_legacy_summary()
    {
        var policy = $"LEG-{Guid.NewGuid():N}";
        await SendAsync(HttpMethod.Post, "/api/mig/v1/routing/override", new { objectType = "Policy", key = policy, masterState = "CORE", from = "2020-01-01", reason = "cut-over" });
        var (response, body) = await SendAsync(HttpMethod.Get, $"/api/mig/v1/enquiries/get?policyKey={policy}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["summaryMasterMarks"]![0].Text("master").ShouldBe("CORE");
        body["legacySummaries"]!.AsArray().ShouldBeEmpty();
        body["degraded"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task Legacy_failure_returns_the_marks_with_a_degraded_flag()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/mig/v1/enquiries/get?policyKey=LEG-DOWN");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["degraded"]!.GetValue<bool>().ShouldBeTrue();
        body.Text("degradedReason").ShouldBe("MIG-ERR-LEGACY-UNAVAILABLE");
        body["summaryMasterMarks"]!.AsArray().Count.ShouldBe(1);
        body["legacySummaries"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task Legacy_timeout_returns_the_marks_with_a_degraded_flag()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, "/api/mig/v1/enquiries/get?claimKey=LEG-SLOW");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body!["degraded"]!.GetValue<bool>().ShouldBeTrue();
        body["summaryMasterMarks"]![0].Text("objectType").ShouldBe("Claim");
    }

    [Fact]
    public async Task Unknown_legacy_key_and_other_roles_are_handled()
    {
        var (response, body) = await SendAsync(HttpMethod.Get, $"/api/mig/v1/enquiries/get?policyKey=POL-{Guid.NewGuid():N}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body!["legacySummaries"]!.AsArray().ShouldBeEmpty();
        body["degraded"]!.GetValue<bool>().ShouldBeFalse();

        (await SendAsync(HttpMethod.Get, "/api/mig/v1/enquiries/get?policyKey=LEG-1", roles: "Staff.Finance")).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
