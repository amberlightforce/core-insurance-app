using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.SharedKernel.Identifiers;
using Shouldly;

namespace CoreIns.IntegrationTests.Data;

/// <summary>Test helper (BO-DAT-07): drives the purpose-grant routes the way two people would (one requests, a second decides).</summary>
internal static class DataGrantApi
{
    public const string Maker = "grant-maker";
    public const string Checker = "grant-checker";

    public static string Key(string user) => $"USER:{user}";

    public static async Task<JsonNode?> SendAsync(ApiHostFactory factory, HttpMethod method, string path, object? body = null, string roles = "Platform.Admin", string? user = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, roles);
        if (user is not null)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, user);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(expected, text);
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    public static string Expiry(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Requests a grant (by <see cref="Maker"/>) and, when asked, approves it (by <see cref="Checker"/>); returns the grant id.</summary>
    public static async Task<string> GrantAsync(ApiHostFactory factory, string grantee, string purpose, string dataSet, string[] columns, bool approve = true, int days = 30)
    {
        var requested = await SendAsync(factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/request", new { purpose, dataSet, columns, grantee, expiry = Expiry(days) }, user: Maker);
        var id = requested!["grant"]!["grantId"]!.ToString();
        if (approve)
        {
            await SendAsync(factory, HttpMethod.Post, "/api/dat/v1/purpose-grants/decide", new { grantId = id, decision = "APPROVE" }, user: Checker);
        }

        return id;
    }

    /// <summary>The grants a lineage trace needs (row ids, amounts and raw-event aggregate ids) for the grantee.</summary>
    public static async Task GrantTraceAsync(ApiHostFactory factory, string grantee, string purpose = "AUDIT")
    {
        await GrantAsync(factory, grantee, purpose, "rpt_conformed.fact_premium", ["row_id", "source_event_id", "amount"]);
        await GrantAsync(factory, grantee, purpose, "rpt_conformed.fact_claim_movement", ["row_id", "source_event_id", "amount"]);
        await GrantAsync(factory, grantee, purpose, "rpt_raw.event_ledger", ["event_id", "aggregate_id"]);
    }
}
