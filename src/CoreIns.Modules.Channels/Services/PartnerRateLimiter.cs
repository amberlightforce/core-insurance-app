using System.Collections.Concurrent;
using CoreIns.SharedKernel;

namespace CoreIns.Modules.Channels.Services;

/// <summary>
/// The rate limit hook of the partner API (NX-OT-05). The default is an in-process fixed window per client; a shared limiter (several nodes) replaces it
/// by registering another implementation. Returns false when the client has used its allowance for the current minute.
/// </summary>
internal interface IPartnerRateLimiter
{
    bool TryAcquire(Guid clientId, int perMinute, Instant now);
}

/// <summary>Fixed one-minute windows kept in memory. TODO(hardening): not shared across nodes; the window resets at the minute boundary (bursts of 2x are possible).</summary>
internal sealed class FixedWindowPartnerRateLimiter : IPartnerRateLimiter
{
    private readonly ConcurrentDictionary<Guid, (long Minute, int Count)> _windows = new();

    public bool TryAcquire(Guid clientId, int perMinute, Instant now)
    {
        var minute = now.ToDateTimeOffset().ToUnixTimeSeconds() / 60;
        var allowed = false;
        _windows.AddOrUpdate(
            clientId,
            _ =>
            {
                allowed = perMinute >= 1;
                return (minute, 1);
            },
            (_, current) =>
            {
                if (current.Minute != minute)
                {
                    allowed = true;
                    return (minute, 1);
                }

                allowed = current.Count < perMinute;
                return allowed ? (minute, current.Count + 1) : current;
            });
        return allowed;
    }
}
