using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using static CoreIns.IntegrationTests.Party.PartyApi;

namespace CoreIns.IntegrationTests.Documents;

/// <summary>BO-DOC-10: e-signature envelopes with the stub provider stub-sign (create, send, remind, void, signed callbacks).</summary>
public sealed class SignatureTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Admin = "Platform.Admin";
    private const string Secret = "test-only-signature-secret";
    private const string Provider = "/api/doc/v1/provider-events/stub-sign";

    private readonly ApiHostFactory _factory = new(database.AppConnectionString, settings: new Dictionary<string, string?> { ["Documents:SignatureWebhookSecret"] = Secret });

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task ExecAsync(string sql)
    {
        await using var source = NpgsqlDataSource.Create(database.SuperuserConnectionString);
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string> NewDocumentAsync(HttpClient client)
    {
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/documents/request", new
        {
            documentType = "DT-WITHDRAWAL-ACK",
            subject = new { module = "POL", type = "Policy", id = "SIG-" + Guid.NewGuid().ToString("N") },
            recipients = new[] { new { role = "ADDRESSEE", partyId = Guid.CreateVersion7() } },
            deliveryInstruction = new { mode = "EXPLICIT", channel = "EMAIL" },
            payloadSupplement = new
            {
                requestNo = Guid.NewGuid().ToString(),
                placeholders = new { customerName = "Maria", policyNo = "POL1", withdrawalDate = "2026-10-02" },
            },
        }, roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body.Text("documentId");
    }

    private static object Signatory(string role, int? order = null, string identifier = "maria.p@example.org") =>
        new { role, partyId = Guid.CreateVersion7(), identifier, order };

    private static async Task<JsonNode> CreateAsync(HttpClient client, string documentId, params object[] signatories)
    {
        var (response, body) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/create-envelope",
            new { documentIds = new[] { documentId }, signatories }, roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!["envelope"]!;
    }

    private static string Hmac(string eventId, string envelopeId, string signerId, string type, string secret = Secret)
    {
        var data = $"{eventId}|{envelopeId}|{signerId}|{type}";
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(data)));
    }

    private static async Task<(HttpResponseMessage Response, JsonNode? Body)> CallbackAsync(
        HttpClient client, string envelopeId, string signerId, string type, string? eventId = null, string? signature = null, bool sign = true)
    {
        eventId ??= Guid.NewGuid().ToString();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Provider, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, Admin);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (sign)
        {
            request.Headers.Add("X-Provider-Signature", signature ?? Hmac(eventId, envelopeId, signerId, type));
        }

        request.Content = JsonContent.Create(new { providerEventId = eventId, envelopeId, signerId, eventType = type });
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    private static async Task<JsonNode> GetAsync(HttpClient client, string envelopeId)
    {
        var (response, body) = await SendAsync(client, HttpMethod.Get, $"/api/doc/v1/signatures/{envelopeId}", roles: Admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        return body!["envelope"]!;
    }

    [Fact]
    public async Task An_envelope_runs_from_draft_through_ordered_signing_to_completed()
    {
        using var client = _factory.CreateClient();
        var documentId = await NewDocumentAsync(client);
        var envelope = await CreateAsync(client, documentId, Signatory("POLICYHOLDER", 1), Signatory("INSURER", 2, "claims@example.org"));
        var id = envelope.Text("envelopeId");
        envelope.Text("status").ShouldBe("Draft");
        envelope.Text("provider").ShouldBe("stub-sign");
        envelope.Text("signatories.0.status").ShouldBe("Pending");
        envelope.Text("signatories.0.maskedIdentifier").ShouldBe("m***@example.org");
        envelope.ToJsonString().ShouldNotContain("maria.p@example.org");
        var first = envelope.Text("signatories.0.signerId");
        var second = envelope.Text("signatories.1.signerId");

        // Nothing can be reminded or signed before the envelope is sent.
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/remind", new { envelopeId = id }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var (sent, sentBody) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = id }, roles: Admin);
        sent.StatusCode.ShouldBe(HttpStatusCode.OK, sentBody?.ToJsonString());
        sentBody.Text("envelope.status").ShouldBe("Sent");
        sentBody.Text("envelope.signatories.0.status").ShouldBe("Notified");
        sentBody.Text("envelope.signatories.1.status").ShouldBe("Pending");
        sentBody.Text("envelope.providerRef").ShouldStartWith("stub-sign:");
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = id }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (_, reminded) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/remind", new { envelopeId = id }, roles: Admin);
        reminded.Text("remindedCount").ShouldBe("1");
        reminded.Text("envelope.signatories.0.reminderCount").ShouldBe("1");
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/remind", new { envelopeId = id }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // The second signatory is not notified yet, so a callback for them changes nothing.
        var early = await CallbackAsync(client, id, second, "SIGNED");
        early.Response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        early.Body.Text("outcome").ShouldBe("IGNORED_NOT_NOTIFIED");

        var eventId = Guid.NewGuid().ToString();
        var viewed = await CallbackAsync(client, id, first, "VIEWED");
        viewed.Body.Text("outcome").ShouldBe("APPLIED");
        var signed = await CallbackAsync(client, id, first, "SIGNED", eventId);
        signed.Body.Text("outcome").ShouldBe("APPLIED");
        signed.Body.Text("deliveryStatus").ShouldBe("Sent");
        (await CallbackAsync(client, id, first, "SIGNED", eventId)).Body.Text("outcome").ShouldBe("DUPLICATE");
        var mid = await GetAsync(client, id);
        mid.Text("signatories.0.status").ShouldBe("Signed");
        mid.Text("signatories.1.status").ShouldBe("Notified");

        var done = await CallbackAsync(client, id, second, "SIGNED");
        done.Body.Text("deliveryStatus").ShouldBe("Completed");
        var final = await GetAsync(client, id);
        final.Text("status").ShouldBe("Completed");
        var signedArchive = final.Text("documents.0.signedArchiveId");
        var (archive, archiveBody) = await SendAsync(client, HttpMethod.Get, $"/api/doc/v1/archives/{signedArchive}", roles: Admin);
        archive.StatusCode.ShouldBe(HttpStatusCode.OK, archiveBody?.ToJsonString());

        // A finished envelope accepts no more changes.
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/void", new { envelopeId = id, reason = "late" }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = id }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_decline_ends_the_envelope_and_a_void_cancels_a_sent_one()
    {
        using var client = _factory.CreateClient();
        var declined = await CreateAsync(client, await NewDocumentAsync(client), Signatory("POLICYHOLDER"));
        var id = declined.Text("envelopeId");
        await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = id }, roles: Admin);
        var result = await CallbackAsync(client, id, declined.Text("signatories.0.signerId"), "DECLINED");
        result.Body.Text("deliveryStatus").ShouldBe("Declined");
        (await GetAsync(client, id)).Text("signatories.0.status").ShouldBe("Declined");

        var cancelled = await CreateAsync(client, await NewDocumentAsync(client), Signatory("POLICYHOLDER"));
        var voidId = cancelled.Text("envelopeId");
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/void", new { envelopeId = voidId, reason = "" }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = voidId }, roles: Admin);
        var (voided, body) = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/void", new { envelopeId = voidId, reason = "Customer asked to stop" }, roles: Admin);
        voided.StatusCode.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        body.Text("envelope.status").ShouldBe("Voided");
        body.Text("envelope.voidReason").ShouldBe("Customer asked to stop");
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/void", new { envelopeId = voidId, reason = "again" }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var late = await CallbackAsync(client, voidId, cancelled.Text("signatories.0.signerId"), "SIGNED");
        late.Body.Text("outcome").ShouldBe("IGNORED_NOT_SENT");
        late.Body.Text("deliveryStatus").ShouldBe("Voided");
    }

    [Fact]
    public async Task An_overdue_sent_envelope_reads_as_expired_and_takes_no_signature()
    {
        using var client = _factory.CreateClient();
        var envelope = await CreateAsync(client, await NewDocumentAsync(client), Signatory("POLICYHOLDER"));
        var id = envelope.Text("envelopeId");
        await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = id }, roles: Admin);
        await ExecAsync($"UPDATE doc.signature_envelope SET deadline = now() - interval '1 hour' WHERE envelope_id = '{id}'");
        (await GetAsync(client, id)).Text("status").ShouldBe("Expired");
        var result = await CallbackAsync(client, id, envelope.Text("signatories.0.signerId"), "SIGNED");
        result.Body.Text("outcome").ShouldBe("IGNORED_NOT_SENT");
        result.Body.Text("deliveryStatus").ShouldBe("Expired");
    }

    [Fact]
    public async Task Bad_input_levels_roles_and_ids_are_refused()
    {
        using var client = _factory.CreateClient();
        var documentId = await NewDocumentAsync(client);
        var noEmail = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/create-envelope",
            new { documentIds = new[] { documentId }, signatories = new[] { Signatory("POLICYHOLDER", identifier: "not-an-email") } }, roles: Admin);
        noEmail.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        noEmail.Body.Text("code").ShouldBe("DOC-ERR-SIGNATORY-IDENTIFIER-MISSING");

        var qualified = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/create-envelope",
            new { documentIds = new[] { documentId }, signatories = new[] { Signatory("POLICYHOLDER") }, level = "QUALIFIED" }, roles: Admin);
        qualified.Response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        qualified.Body.Text("code").ShouldBe("DOC-ERR-PROVIDER-UNAVAILABLE");

        var unknown = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/create-envelope",
            new { documentIds = new[] { Guid.CreateVersion7() }, signatories = new[] { Signatory("POLICYHOLDER") } }, roles: Admin);
        unknown.Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var past = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/create-envelope",
            new { documentIds = new[] { documentId }, signatories = new[] { Signatory("POLICYHOLDER") }, deadline = "2020-01-01T00:00:00Z" }, roles: Admin);
        past.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var viewer = await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/create-envelope",
            new { documentIds = new[] { documentId }, signatories = new[] { Signatory("POLICYHOLDER") } }, roles: "Viewer");
        viewer.Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(client, HttpMethod.Get, $"/api/doc/v1/signatures/{Guid.CreateVersion7()}", roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = Guid.CreateVersion7() }, roles: Admin)).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_callback_without_a_valid_signature_is_refused()
    {
        using var client = _factory.CreateClient();
        var envelope = await CreateAsync(client, await NewDocumentAsync(client), Signatory("POLICYHOLDER"));
        var id = envelope.Text("envelopeId");
        var signer = envelope.Text("signatories.0.signerId");
        await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = id }, roles: Admin);

        (await CallbackAsync(client, id, signer, "SIGNED", sign: false)).Response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CallbackAsync(client, id, signer, "SIGNED", signature: new string('a', 64))).Response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var wrongSecret = Hmac("E1", id, signer, "SIGNED", "other-secret");
        (await CallbackAsync(client, id, signer, "SIGNED", "E1", wrongSecret)).Response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync(client, id)).Text("status").ShouldBe("Sent");
    }

    [Fact]
    public async Task Without_a_configured_secret_every_signature_callback_is_refused()
    {
        await using var open = new ApiHostFactory(database.AppConnectionString);
        using var client = open.CreateClient();
        var envelope = await CreateAsync(client, await NewDocumentAsync(client), Signatory("POLICYHOLDER"));
        var id = envelope.Text("envelopeId");
        var signer = envelope.Text("signatories.0.signerId");
        await SendAsync(client, HttpMethod.Post, "/api/doc/v1/signatures/send", new { envelopeId = id }, roles: Admin);
        (await CallbackAsync(client, id, signer, "SIGNED")).Response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
