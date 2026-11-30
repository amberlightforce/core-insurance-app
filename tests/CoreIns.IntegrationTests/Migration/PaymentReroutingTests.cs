using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Contracts.Events;
using CoreIns.Modules.Migration.Services.Coexistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Testing.Contracts.Fakes.Billing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.IntegrationTests.Migration;

/// <summary>
/// BO-MIG-13: misdirected-payment rerouting. A <c>PaymentReceived</c> for a policy that routing still marks legacy or transitioning is queued once per
/// receipt, handed off in a CSV file and acknowledged by legacy; a payment for a core-mastered or core-native policy is not touched. The billing account
/// read is the Billing contract's test double; routing and the queue are real. All data is synthetic.
/// </summary>
public sealed class PaymentReroutingTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private const string Manager = "Platform.Admin,Staff.MigrationManager";
    private readonly ConcurrentDictionary<string, string> _policyOfAccount = new();
    private ApiHostFactory? _root;
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client ??= Create();

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_root is not null)
        {
            await _root.DisposeAsync();
        }
    }

    private HttpClient Create()
    {
        _root = new ApiHostFactory(database.AppConnectionString);
        var accounts = new FakeBillingBillingAccountService();
        var canned = accounts.Canned<BillingAccountGetResponse>("bil.BillingAccount.get");
        accounts.Setup("bil.BillingAccount.get", call =>
        {
            var id = (string)call.Arguments[0]!;
            var number = _policyOfAccount[id];
            return canned with
            {
                Account = canned.Account with
                {
                    BillingAccountId = new BillingAccountId(Guid.Parse(id)),
                    Terms = [canned.Account.Terms[0] with { PolicyNumber = PolicyNumber.Parse(number), PolicyId = PolicyId.New() }],
                },
            };
        });
        _factory = _root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IBillingBillingAccountService>(accounts)));
        return _factory.CreateClient();
    }

    private static string Id() => Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private async Task RouteAsync(string key, string state) =>
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/routing/override", new { objectType = "Policy", key, masterState = state, from = "2020-01-01", to = (string?)null, reason = "BO-MIG-13 test" }))
            .Response.StatusCode.ShouldBe(HttpStatusCode.OK);

    /// <summary>Delivers one <c>PaymentReceived</c> for a new billing account whose only policy is <paramref name="policyKey"/>; returns the receipt id.</summary>
    private async Task<(Guid Receipt, string Number)> PayAsync(string policyKey, decimal amount, Guid? receipt = null)
    {
        _ = Client;
        var account = Guid.NewGuid();
        _policyOfAccount[account.ToString("D")] = policyKey;
        var receiptId = receipt ?? Guid.NewGuid();
        var number = "RC-" + Id();
        var envelope = new EventEnvelope
        {
            EventId = EventId.New(), EventType = EventTypeName.Parse("PaymentReceived"), SchemaVersion = "1.0", Producer = ModuleCode.BIL, AggregateType = "BillingAccount",
            AggregateId = account.ToString("D"), OccurredAt = Instant.FromUtcDateTime(DateTime.UtcNow), RecordedAt = Instant.FromUtcDateTime(DateTime.UtcNow),
            LegalEntity = LegalEntityCode.Parse("GR-TEST"), Jurisdiction = Jurisdiction.Parse("GR"), ConfigurationHash = ConfigurationHash.Parse(new string('a', 64)),
            BusinessKeys = BusinessKeys.Empty.With("billingAccountId", account.ToString("D")).With("receiptId", receiptId.ToString("D")), CorrelationId = CorrelationId.New(),
            Actor = ActorRef.Service("test-events"), Origin = EventOrigin.Live, DataClassification = DataClassification.P0, Payload = new JsonObject(),
        };
        var payload = new PaymentReceivedV1
        {
            ReceiptId = new PaymentId(receiptId), ReceiptNumber = ReceiptNumber.Parse(number), Channel = "BANK", Method = "BANK_TRANSFER", Amount = Money.Of(amount, "EUR"),
            ValueDate = new BusinessDate(new DateOnly(2027, 3, 15)), AccountingDate = new BusinessDate(new DateOnly(2027, 3, 15)),
        };
        await using var scope = _factory!.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
        context.Actor = ActorRef.Service("test-events");
        context.LegalEntity = LegalEntityCode.Parse("GR-TEST");
        context.Jurisdiction = Jurisdiction.Parse("GR");
        await new PaymentReceivedRerouteHandler(scope.ServiceProvider.GetRequiredService<PaymentRerouting>()).HandleAsync(envelope, payload, Ct);
        return (receiptId, number);
    }

    private async Task<JsonArray> ListAsync(string? status = null)
    {
        var response = await SendAsync(HttpMethod.Get, "/api/mig/v1/misdirected-payments?limit=500" + (status is null ? "" : "&status=" + status));
        response.Response.StatusCode.ShouldBe(HttpStatusCode.OK, response.Body?.ToJsonString());
        return response.Body!["items"]!.AsArray();
    }

    [Fact]
    public async Task A_payment_for_a_legacy_policy_is_held_once_handed_off_in_a_file_and_acknowledged()
    {
        var key = "LEG-" + Id();
        await RouteAsync(key, "NONE");
        var (receipt, number) = await PayAsync(key, 120.5m);
        await PayAsync(key, 99m, receipt); // redelivery of the same receipt (another account row): reported once

        var mine = (await ListAsync()).Where(i => i!["receiptId"]!.GetValue<string>() == receipt.ToString("D")).ToList();
        mine.Count.ShouldBe(1);
        var item = mine[0]!;
        item["status"]!.GetValue<string>().ShouldBe("HELD");
        item["policyKey"]!.GetValue<string>().ShouldBe(key);
        item["masterState"]!.GetValue<string>().ShouldBe("LegacyMaster");
        item["amount"]!.GetValue<string>().ShouldBe("120.50");
        item["currency"]!.GetValue<string>().ShouldBe("EUR");
        var id = item["id"]!.GetValue<string>();

        // Acknowledging before the hand-off is refused.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/acknowledge", new { id, legacyReference = "L-1" })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var handoff = await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/handoff", new { note = "weekly" });
        handoff.Response.StatusCode.ShouldBe(HttpStatusCode.OK, handoff.Body?.ToJsonString());
        var content = handoff.Body!["content"]!.GetValue<string>();
        content.ShouldStartWith("item_id,receipt_number,policy_key,amount,currency,value_date");
        content.ShouldContain($"\"{number}\",\"{key}\",120.50,\"EUR\",2027-03-15");
        handoff.Body["format"]!.GetValue<string>().ShouldBe("CSV");
        handoff.Body["items"]!.AsArray().Any(i => i!["id"]!.GetValue<string>() == id).ShouldBeTrue();

        // Handed off items are not in the next file.
        var again = await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/handoff", new { });
        again.Body!["content"]!.GetValue<string>().ShouldNotContain(key);
        (await ListAsync("HANDED_OFF")).Any(i => i!["id"]!.GetValue<string>() == id).ShouldBeTrue();

        var acknowledged = await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/acknowledge", new { id, legacyReference = "L-2027-77" });
        acknowledged.Response.StatusCode.ShouldBe(HttpStatusCode.OK, acknowledged.Body?.ToJsonString());
        acknowledged.Body!["status"]!.GetValue<string>().ShouldBe("ACKNOWLEDGED");
        acknowledged.Body["legacyReference"]!.GetValue<string>().ShouldBe("L-2027-77");

        // Same reference again is a no-op; a different one is refused.
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/acknowledge", new { id, legacyReference = "L-2027-77" })).Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/acknowledge", new { id, legacyReference = "L-OTHER" })).Response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_transitioning_policy_is_held_but_core_mastered_and_core_native_payments_are_untouched()
    {
        var transitioning = "TRN-" + Id();
        var core = "COR-" + Id();
        var native = "NAT-" + Id();
        await RouteAsync(transitioning, "TRANSITIONING");
        await RouteAsync(core, "CORE");

        var (t, _) = await PayAsync(transitioning, 10m);
        var (c, _) = await PayAsync(core, 20m);
        var (n, _) = await PayAsync(native, 30m);

        var all = (await ListAsync()).Select(i => i!["receiptId"]!.GetValue<string>()).ToList();
        all.ShouldContain(t.ToString("D"));
        all.ShouldNotContain(c.ToString("D"));
        all.ShouldNotContain(n.ToString("D"));
        (await ListAsync()).First(i => i!["receiptId"]!.GetValue<string>() == t.ToString("D"))!["masterState"]!.GetValue<string>().ShouldBe("Transitioning");
    }

    [Fact]
    public async Task The_queue_is_read_only_for_unauthorised_roles_and_bad_input_is_refused()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/mig/v1/misdirected-payments", UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, "Staff.Underwriter");
        request.Headers.Add(TestAuthHandler.UserHeader, "nobody");
        (await Client.SendAsync(request, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, "/api/mig/v1/misdirected-payments?status=BOGUS")).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/acknowledge", new { id = Guid.NewGuid(), legacyReference = "X" })).Response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, "/api/mig/v1/misdirected-payments/acknowledge", new { id = Guid.NewGuid(), legacyReference = "" })).Response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    private async Task<(HttpResponseMessage Response, JsonNode? Body)> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add(TestAuthHandler.RolesHeader, Manager);
        request.Headers.Add(TestAuthHandler.UserHeader, "mia");
        request.Headers.AcceptLanguage.ParseAdd("en");
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(body ?? new { });
        }

        var response = await Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length == 0 ? null : JsonNode.Parse(text));
    }
}
