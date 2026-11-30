using System.Net;
using CoreIns.Modules.Channels.Events;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Testing.Contracts.Fakes.Party;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.IntegrationTests.Channels;

/// <summary>Webhook transport double: records every request and answers with a configurable status.</summary>
internal sealed class FakeWebhookTransport : IWebhookTransport
{
    public int Status { get; set; } = 200;

    public List<(Uri Endpoint, string Body, IReadOnlyDictionary<string, string> Headers)> Requests { get; } = [];

    public Task<WebhookSendResult> SendAsync(Uri endpoint, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        Requests.Add((endpoint, body, headers));
        return Task.FromResult(new WebhookSendResult(Status, null));
    }
}

/// <summary>
/// BO-CHN-08: API products, partners, clients and webhooks. The partner scope of the claim API (BO-CHN-07) is covered in <see cref="PortalClaimsApiTests"/>;
/// here a suspended client is refused, a partner reaches only its own client's webhooks, deliveries are signed, retried and replayed, and the rate limit hook answers 429.
/// </summary>
public sealed class PartnerFoundationApiTests(PostgresFixture database) : PortalEngagementHost(database), IClassFixture<PostgresFixture>
{
    private static readonly string[] ClaimsScope = ["claims"];
    private static readonly string[] RenewalEvents = ["pol.RenewalOffered"];
    private readonly FakeWebhookTransport _transport = new();
    private readonly FakePartyProducerOfRecordService _producers = new();

    protected override void ConfigureExtra(IServiceCollection services, CoreIns.Testing.Contracts.Fakes.Policy.FakePolicyPolicyService policies)
    {
        var por = _producers.Canned<ProducerOfRecordGetResponse>("pty.ProducerOfRecord.get");
        _producers.Setup("pty.ProducerOfRecord.get", _ => por with { Current = por.Current! with { ProducerCode = "PC1" } });
        services.RemoveAll<IPartyProducerOfRecordService>();
        services.AddSingleton<IPartyProducerOfRecordService>(_producers);
        services.RemoveAll<IWebhookTransport>();
        services.AddSingleton<IWebhookTransport>(_transport);
    }

    private Task<(HttpResponseMessage Response, System.Text.Json.Nodes.JsonNode? Body, string Text)> Admin(string path, object body, string user = "admin-1") =>
        SendAsync(HttpMethod.Post, path, "Platform.Admin", user, body);

    [Fact]
    public async Task Product_lifecycle_is_ordered_unique_and_admin_only()
    {
        var code = "LC-" + Id();
        var created = await Admin("/api/chn/v1/api-products", new { code, name = "Lifecycle", scopes = ClaimsScope, rateLimitPerMinute = 60 });
        created.Response.StatusCode.ShouldBe(HttpStatusCode.OK, created.Text);
        var id = created.Body!["product"]!["productId"]!.GetValue<string>();
        created.Body["product"]!["state"]!.GetValue<string>().ShouldBe("DRAFT");
        (await Admin("/api/chn/v1/api-products", new { code, name = "Again", scopes = ClaimsScope, rateLimitPerMinute = 60 })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PostAsync("/api/chn/v1/api-products", "partner-x", new { code = "X-" + Id(), name = "No", scopes = ClaimsScope, rateLimitPerMinute = 60 }, "Partner.Api"))
            .Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await Admin("/api/chn/v1/api-products/deprecate", new { productId = id })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Admin("/api/chn/v1/api-products/publish", new { productId = id })).Body!["product"]!["state"]!.GetValue<string>().ShouldBe("PUBLISHED");
        (await Admin("/api/chn/v1/api-products/publish", new { productId = id })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Admin("/api/chn/v1/api-products/retire", new { productId = id })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Admin("/api/chn/v1/api-products/deprecate", new { productId = id })).Body!["product"]!["state"]!.GetValue<string>().ShouldBe("DEPRECATED");
        (await Admin("/api/chn/v1/api-products/retire", new { productId = id })).Body!["product"]!["state"]!.GetValue<string>().ShouldBe("RETIRED");

        (await GetAsync($"/api/chn/v1/api-products/{id}", "partner-x", "Partner.Api")).Body!["product"]!["code"]!.GetValue<string>().ShouldBe(code);
        (await GetAsync($"/api/chn/v1/api-products/{Guid.NewGuid()}", "partner-x", "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync("/api/chn/v1/api-products?state=retired", "partner-x", "Partner.Api")).Body!["items"]!.AsArray().Count.ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Client_needs_a_second_person_and_a_suspended_client_is_refused()
    {
        var actor = "partner-" + Id();
        var (productId, partnerId, clientId) = await OnboardPartnerAsync(actor, ["PC1"]);
        (await GetAsync("/api/chn/v1/webhooks/deliveries", actor, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // The same token subject cannot be used by a second live client; a bad certificate is refused.
        var request = new { partnerId, name = "Second", actorSubject = actor, certificateThumbprint = new string('b', 64), productIds = new[] { productId } };
        (await Admin("/api/chn/v1/clients/request", request)).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Admin("/api/chn/v1/clients/request", request with { actorSubject = "other-" + Id(), certificateThumbprint = "not-a-thumbprint" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);

        // Maker-checker: the requester cannot approve.
        var other = "partner-" + Id();
        var pending = await Admin("/api/chn/v1/clients/request", request with { actorSubject = other });
        pending.Response.StatusCode.ShouldBe(HttpStatusCode.OK, pending.Text);
        var pendingId = pending.Body!["client"]!["clientId"]!.GetValue<string>();
        (await Admin("/api/chn/v1/clients/approve", new { clientId = pendingId })).Response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync("/api/chn/v1/webhooks/deliveries", other, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Admin("/api/chn/v1/clients/approve", new { clientId = pendingId }, "admin-2")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync("/api/chn/v1/webhooks/deliveries", other, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Suspended: refused at once; approving again reinstates; revoked is final.
        (await Admin("/api/chn/v1/clients/suspend", new { clientId, reason = "Contract dispute" })).Body!["client"]!["state"]!.GetValue<string>().ShouldBe("SUSPENDED");
        (await GetAsync("/api/chn/v1/webhooks/deliveries", actor, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Admin("/api/chn/v1/clients/approve", new { clientId }, "admin-2")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync("/api/chn/v1/webhooks/deliveries", actor, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Admin("/api/chn/v1/clients/revoke", new { clientId, reason = "Offboarded" })).Body!["client"]!["state"]!.GetValue<string>().ShouldBe("REVOKED");
        (await Admin("/api/chn/v1/clients/approve", new { clientId }, "admin-2")).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await GetAsync("/api/chn/v1/webhooks/deliveries", actor, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Rate_limit_hook_answers_429_beyond_the_product_limit()
    {
        var actor = "partner-" + Id();
        await OnboardPartnerAsync(actor, ["PC1"], ratePerMinute: 2);
        (await GetAsync("/api/chn/v1/webhooks/deliveries", actor, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync("/api/chn/v1/webhooks/deliveries", actor, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var limited = await GetAsync("/api/chn/v1/webhooks/deliveries", actor, "Partner.Api");
        limited.Response.StatusCode.ShouldBe((HttpStatusCode)429, limited.Text);
        limited.Text.ShouldContain("CHN-ERR-RATE-LIMITED");
    }

    [Fact]
    public async Task Webhook_is_verified_signed_retried_and_replayed_idempotently()
    {
        var actor = "partner-" + Id();
        var (_, _, clientId) = await OnboardPartnerAsync(actor, ["PC1"]);
        var other = "partner-" + Id();
        await OnboardPartnerAsync(other, ["PC2"]);

        foreach (var bad in new[] { "http://hooks.example.com/x", "https://localhost/x", "https://10.0.0.5/x", "ftp://hooks.example.com" })
        {
            var refused = await PostAsync("/api/chn/v1/webhooks/subscribe", actor, new { clientId, endpoint = bad, eventTypes = RenewalEvents }, "Partner.Api");
            refused.Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent, bad + " " + refused.Text);
        }

        // Another partner cannot subscribe for this client.
        (await PostAsync("/api/chn/v1/webhooks/subscribe", other, new { clientId, endpoint = "https://hooks.example.com/x", eventTypes = RenewalEvents }, "Partner.Api"))
            .Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var subscribed = await PostAsync("/api/chn/v1/webhooks/subscribe", actor, new { clientId, endpoint = "https://hooks.example.com/x", eventTypes = RenewalEvents }, "Partner.Api");
        subscribed.Response.StatusCode.ShouldBe(HttpStatusCode.OK, subscribed.Text);
        var subscriptionId = subscribed.Body!["subscription"]!["subscriptionId"]!.GetValue<string>();
        var secret = subscribed.Body["signingSecret"]!.GetValue<string>();
        subscribed.Body["subscription"]!["state"]!.GetValue<string>().ShouldBe("PENDING_VERIFICATION");

        // An unverified endpoint gets nothing; a failed ping keeps it unverified; a 2xx ping verifies it and is signed.
        _transport.Status = 500;
        (await PostAsync("/api/chn/v1/webhooks/verify", actor, new { subscriptionId }, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableContent);
        _transport.Status = 200;
        _transport.Requests.Clear();
        (await PostAsync("/api/chn/v1/webhooks/verify", other, new { subscriptionId }, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var verified = await PostAsync("/api/chn/v1/webhooks/verify", actor, new { subscriptionId }, "Partner.Api");
        verified.Body!["subscription"]!["state"]!.GetValue<string>().ShouldBe("ACTIVE");
        var ping = _transport.Requests.Single();
        WebhookSigner.Verify(secret, ping.Headers[WebhookSigner.SignatureHeader], ping.Body, Instant.FromUtcDateTime(DateTime.UtcNow), TimeSpan.FromMinutes(5)).ShouldBeTrue();

        // The owner event reaches the subscription of the partner that holds the policy (PC1) and only that one; a redelivery queues nothing new.
        var policy = Guid.NewGuid().ToString("D");
        var envelope = PortalEngagementApiTests.Envelope("RenewalOffered", "Policy", policy, ("policyId", policy));
        await using (var scope = Factory().Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
            context.Actor = ActorRef.Service("test-events");
            context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
            context.Jurisdiction = Jurisdiction.Parse("GR");
            var enqueuer = scope.ServiceProvider.GetRequiredService<WebhookEnqueuer>();
            await enqueuer.EnqueueAsync(envelope, "pol.RenewalOffered", new { offerVersion = 1 }, TestContext.Current.CancellationToken);
            await enqueuer.EnqueueAsync(envelope, "pol.RenewalOffered", new { offerVersion = 1 }, TestContext.Current.CancellationToken);
        }

        var queued = await GetAsync($"/api/chn/v1/webhooks/deliveries?subscriptionId={subscriptionId}", actor, "Partner.Api");
        var items = queued.Body!["items"]!.AsArray();
        items.Count.ShouldBe(1, queued.Text);
        items[0]!["delivery"]!["state"]!.GetValue<string>().ShouldBe("PENDING");
        var deliveryId = items[0]!["delivery"]!["deliveryId"]!.GetValue<string>();
        (await GetAsync($"/api/chn/v1/webhooks/deliveries?subscriptionId={subscriptionId}", other, "Partner.Api")).Body!["items"]!.AsArray().Count.ShouldBe(0);

        // First pass fails (500): FAILED with a retry time. Second pass is not due yet, so nothing is sent.
        _transport.Requests.Clear();
        _transport.Status = 500;
        var runner = Factory().Services.GetRequiredService<WebhookDeliveryRunner>();
        (await runner.RunAsync(TestContext.Current.CancellationToken)).ShouldBeGreaterThanOrEqualTo(1);
        var failed = (await GetAsync($"/api/chn/v1/webhooks/deliveries?subscriptionId={subscriptionId}", actor, "Partner.Api")).Body!["items"]![0]!["delivery"]!;
        failed["state"]!.GetValue<string>().ShouldBe("FAILED");
        failed["attempts"]!.GetValue<int>().ShouldBe(1);
        failed["lastStatusCode"]!.GetValue<int>().ShouldBe(500);
        var before = _transport.Requests.Count;
        await runner.RunAsync(TestContext.Current.CancellationToken);
        _transport.Requests.Count.ShouldBe(before, "the retry waits for its backoff");

        // A replay re-queues the same delivery (same event id); repeating it changes nothing more; then it is delivered with a valid signature.
        var replay = await PostAsync("/api/chn/v1/webhooks/replay", actor, new { deliveryId }, "Partner.Api");
        replay.Body!["delivery"]!["state"]!.GetValue<string>().ShouldBe("PENDING");
        var again = await PostAsync("/api/chn/v1/webhooks/replay", actor, new { deliveryId }, "Partner.Api");
        again.Body!["delivery"]!["deliveryId"]!.GetValue<string>().ShouldBe(deliveryId);
        again.Body["delivery"]!["state"]!.GetValue<string>().ShouldBe("PENDING");
        (await PostAsync("/api/chn/v1/webhooks/replay", other, new { deliveryId }, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        _transport.Status = 200;
        _transport.Requests.Clear();
        await runner.RunAsync(TestContext.Current.CancellationToken);
        var sent = _transport.Requests.Single();
        sent.Headers[WebhookSigner.DeliveryIdHeader].ShouldBe(deliveryId);
        sent.Headers[WebhookSigner.EventTypeHeader].ShouldBe("pol.RenewalOffered");
        sent.Headers[WebhookSigner.EventIdHeader].ShouldBe(envelope.EventId.Value.ToString("D"));
        WebhookSigner.Verify(secret, sent.Headers[WebhookSigner.SignatureHeader], sent.Body, Instant.FromUtcDateTime(DateTime.UtcNow), TimeSpan.FromMinutes(5)).ShouldBeTrue();
        (await GetAsync($"/api/chn/v1/webhooks/deliveries?subscriptionId={subscriptionId}&state=delivered", actor, "Partner.Api")).Body!["items"]!.AsArray().Count.ShouldBe(1);

        // A paused subscription gets nothing; a suspended client is cut off.
        (await PostAsync("/api/chn/v1/webhooks/pause", actor, new { subscriptionId }, "Partner.Api")).Body!["subscription"]!["state"]!.GetValue<string>().ShouldBe("PAUSED");
        (await PostAsync("/api/chn/v1/webhooks/pause", actor, new { subscriptionId, paused = false }, "Partner.Api")).Body!["subscription"]!["state"]!.GetValue<string>().ShouldBe("ACTIVE");
        (await Admin("/api/chn/v1/clients/suspend", new { clientId, reason = "Test" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostAsync("/api/chn/v1/webhooks/pause", actor, new { subscriptionId }, "Partner.Api")).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}

/// <summary>BO-CHN-08: the HMAC signature of a webhook body (no database).</summary>
public sealed class PartnerWebhookSignerTests
{
    [Fact]
    public void Signature_verifies_and_rejects_tampering_a_wrong_secret_and_a_stale_timestamp()
    {
        var secret = WebhookSigner.NewSecret();
        var now = Instant.FromUtcDateTime(new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc));
        var ts = now.ToDateTimeOffset().ToUnixTimeSeconds();
        const string body = "{\"a\":1}";
        var header = WebhookSigner.Sign(secret, ts, body);

        WebhookSigner.Verify(secret, header, body, now, TimeSpan.FromMinutes(5)).ShouldBeTrue();
        WebhookSigner.Verify(secret, header, "{\"a\":2}", now, TimeSpan.FromMinutes(5)).ShouldBeFalse();
        WebhookSigner.Verify(WebhookSigner.NewSecret(), header, body, now, TimeSpan.FromMinutes(5)).ShouldBeFalse();
        WebhookSigner.Verify(secret, header, body, now.Plus(TimeSpan.FromMinutes(6)), TimeSpan.FromMinutes(5)).ShouldBeFalse();
        WebhookSigner.Verify(secret, "garbage", body, now, TimeSpan.FromMinutes(5)).ShouldBeFalse();
        secret.ShouldStartWith("whsec_");
    }

    [Theory]
    [InlineData("https://hooks.example.com/x", true)]
    [InlineData("http://hooks.example.com/x", false)]
    [InlineData("https://localhost/x", false)]
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData("https://192.168.1.4/x", false)]
    [InlineData("https://169.254.169.254/latest", false)]
    [InlineData("https://[::1]/x", false)]
    [InlineData("https://user:pw@hooks.example.com/x", false)]
    public void Endpoint_rules_fail_closed(string endpoint, bool acceptable) => WebhookEndpoint.IsAcceptable(endpoint, out _).ShouldBe(acceptable);
}
