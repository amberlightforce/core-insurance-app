using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Platform.Configuration;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Telemetry;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Channels.Services;

/// <summary>HMAC-SHA256 signature of a webhook body (REQ-CHN-233): header <c>X-CoreIns-Signature: t=&lt;unix seconds&gt;,v1=&lt;hex&gt;</c> over <c>t + "." + body</c>.</summary>
internal static class WebhookSigner
{
    public const string SignatureHeader = "X-CoreIns-Signature";
    public const string EventIdHeader = "X-CoreIns-Event-Id";
    public const string EventTypeHeader = "X-CoreIns-Event-Type";
    public const string DeliveryIdHeader = "X-CoreIns-Delivery-Id";

    public static string NewSecret() => "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static string Sign(string secret, long timestamp, string body)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "." + body));
        return $"t={timestamp.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexStringLower(mac)}";
    }

    /// <summary>What a receiver does: recompute, compare in constant time and refuse a stale timestamp (replay protection).</summary>
    public static bool Verify(string secret, string header, string body, Instant now, TimeSpan tolerance)
    {
        string? t = null;
        string? v1 = null;
        foreach (var part in header.Split(','))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim() == "t")
            {
                t = kv[1].Trim();
            }
            else if (kv.Length == 2 && kv[0].Trim() == "v1")
            {
                v1 = kv[1].Trim();
            }
        }

        if (t is null || v1 is null || !long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var ts))
        {
            return false;
        }

        var age = TimeSpan.FromSeconds(now.ToDateTimeOffset().ToUnixTimeSeconds() - ts);
        if (age.Duration() > tolerance)
        {
            return false;
        }

        var expected = Sign(secret, ts, body);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes($"t={t},v1={v1}"));
    }
}

/// <summary>Endpoint rules: HTTPS only and no literal loopback or private address. TODO(hardening): the connect callback of the default transport re-checks the resolved address.</summary>
internal static class WebhookEndpoint
{
    public static bool IsAcceptable(string? endpoint, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 500 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(parsed.UserInfo) || parsed.IsLoopback
            || parsed.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || parsed.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || parsed.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || parsed.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(parsed.Host.Trim('[', ']'), out var ip) && IsPrivate(ip))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsPrivate(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
        {
            return true;
        }

        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return (b[0] & 0xFE) == 0xFC;
        }

        return b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] is >= 64 and <= 127) || b[0] >= 224;
    }
}

/// <summary>The outcome of one POST to a webhook endpoint.</summary>
internal sealed record WebhookSendResult(int? StatusCode, string? Error)
{
    public bool Success => StatusCode is >= 200 and < 300;
}

/// <summary>Sends one signed request. Replaceable in tests.</summary>
internal interface IWebhookTransport
{
    Task<WebhookSendResult> SendAsync(Uri endpoint, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken);
}

/// <summary>HttpClient transport: 10 s timeout, no redirects, and the connect step refuses private addresses (SSRF).</summary>
internal sealed class HttpWebhookTransport : IWebhookTransport, IDisposable
{
    private readonly HttpClient _client = new(
        new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
                if (addresses.Length == 0 || addresses.Any(WebhookEndpoint.IsPrivate))
                {
                    throw new HttpRequestException("The webhook endpoint resolves to a private address.");
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        })
    { Timeout = TimeSpan.FromSeconds(10) };

    public async Task<WebhookSendResult> SendAsync(Uri endpoint, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(headers);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return new WebhookSendResult((int)response.StatusCode, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new WebhookSendResult(null, ex is TaskCanceledException ? "timeout" : "connection failed");
        }
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>Builds the signed request of a webhook body; shared by the delivery runner and the verification ping.</summary>
internal sealed class WebhookSender(IWebhookTransport transport, IClock clock, WebhookSecretProtector secrets)
{
    public async Task<WebhookSendResult> SendAsync(WebhookSubscriptionRow subscription, Guid deliveryId, Guid eventId, string eventType, string body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (!WebhookEndpoint.IsAcceptable(subscription.Endpoint, out var uri) || uri is null)
        {
            return new WebhookSendResult(null, "endpoint not acceptable");
        }

        var secret = await secrets.RevealAsync(subscription, cancellationToken).ConfigureAwait(false);
        var headers = new Dictionary<string, string>
        {
            [WebhookSigner.SignatureHeader] = WebhookSigner.Sign(secret, clock.Now.ToDateTimeOffset().ToUnixTimeSeconds(), body),
            [WebhookSigner.EventIdHeader] = eventId.ToString("D"),
            [WebhookSigner.EventTypeHeader] = eventType,
            [WebhookSigner.DeliveryIdHeader] = deliveryId.ToString("D"),
        };
        return await transport.SendAsync(uri, body, headers, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// One delivery pass (BO-CHN-08): sends the due deliveries of active subscriptions of approved clients. A non-2xx answer or a failed connection is retried with
/// backoff (1 min, 5 min, 30 min, 2 h, 6 h) until <see cref="ChannelsOptions.WebhookMaxAttempts"/>, then the delivery is DEAD (a replay re-queues it). The
/// receiver deduplicates on the event id header: delivery is at least once.
/// </summary>
internal sealed partial class WebhookDeliveryRunner(
    IServiceScopeFactory scopes, IClock clock, IOptions<StampOptions> stamp, IOptions<ChannelsOptions> options, ILogger<WebhookDeliveryRunner> logger)
{
    public const string ActorId = "chn-webhook-dispatcher";

    private const int BatchSize = 50;

    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6)];

    /// <summary>Runs one pass; returns how many deliveries were attempted.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var legalEntity = stamp.Value.LegalEntity is { Length: > 0 } code
            ? LegalEntityCode.Parse(code)
            : throw new InvalidOperationException("Stamp:LegalEntity is not configured.");
        var jurisdiction = Jurisdiction.Parse(stamp.Value.Country ?? throw new InvalidOperationException("Stamp:Country is not configured."));
        var now = clock.Now;
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var context = services.GetRequiredService<RequestContext>();
            context.Actor = ActorRef.Service(ActorId);
            context.LegalEntity = legalEntity;
            context.Jurisdiction = jurisdiction;
            context.Origin = EventOrigin.Live;
            context.ConfigurationHash = await services.GetRequiredService<IConfigurationResolver>().CurrentHashAsync(null, cancellationToken).ConfigureAwait(false);
            var db = services.GetRequiredService<ChannelsDbContext>();
            var sender = services.GetRequiredService<WebhookSender>();
            var entity = services.GetRequiredService<ILegalEntityDirectory>().Resolve(legalEntity);
            var due = await db.WebhookDeliveries
                .Where(d => d.LegalEntityId == entity && (d.State == WebhookDeliveryStates.Pending || d.State == WebhookDeliveryStates.Failed) && d.NextAttemptAt <= now
                    && db.WebhookSubscriptions.Any(s => s.SubscriptionId == d.SubscriptionId && s.State == WebhookSubscriptionStates.Active
                        && db.Clients.Any(c => c.ClientId == s.ClientId && c.State == ClientStates.Approved)))
                .OrderBy(d => d.NextAttemptAt).Take(BatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var delivery in due)
            {
                var subscription = await db.WebhookSubscriptions.AsNoTracking().SingleAsync(s => s.SubscriptionId == delivery.SubscriptionId, cancellationToken).ConfigureAwait(false);
                var result = await sender.SendAsync(subscription, delivery.DeliveryId, delivery.EventId, delivery.EventType, delivery.Payload, cancellationToken).ConfigureAwait(false);
                Apply(delivery, result);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                if (delivery.State == WebhookDeliveryStates.Dead)
                {
                    LogDead(logger, delivery.DeliveryId, delivery.SubscriptionId);
                }
            }

            return due.Count;
        }
    }

    private void Apply(WebhookDeliveryRow delivery, WebhookSendResult result)
    {
        var now = clock.Now;
        delivery.Attempts++;
        delivery.LastStatusCode = result.StatusCode;
        if (result.Success)
        {
            delivery.State = WebhookDeliveryStates.Delivered;
            delivery.DeliveredAt = now;
            delivery.LastError = null;
            return;
        }

        delivery.LastError = result.Error ?? $"HTTP {result.StatusCode}";
        if (delivery.Attempts >= options.Value.WebhookMaxAttempts)
        {
            delivery.State = WebhookDeliveryStates.Dead;
            return;
        }

        delivery.State = WebhookDeliveryStates.Failed;
        delivery.NextAttemptAt = now.Plus(Backoff[Math.Min(delivery.Attempts - 1, Backoff.Length - 1)]);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Webhook delivery {DeliveryId} of subscription {SubscriptionId} is dead after the last attempt.")]
    private static partial void LogDead(ILogger logger, Guid deliveryId, Guid subscriptionId);
}

/// <summary>The hosted job: runs <see cref="WebhookDeliveryRunner"/> every <see cref="ChannelsOptions.WebhookSweepIntervalSeconds"/> seconds (worker role only).</summary>
internal sealed partial class WebhookDispatcher(WebhookDeliveryRunner runner, IOptions<ChannelsOptions> options, ILogger<WebhookDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.WebhookSweepIntervalSeconds)));
        do
        {
            try
            {
                await runner.RunAsync(stoppingToken).ConfigureAwait(false);
                CoreInsMetrics.SweeperSucceeded("webhook-delivery");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRunFailed(logger, ex);
                CoreInsMetrics.SweeperFailed("webhook-delivery");
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The webhook delivery pass failed.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
