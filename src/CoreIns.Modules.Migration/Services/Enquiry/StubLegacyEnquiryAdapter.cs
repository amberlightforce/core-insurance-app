using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Platform.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Migration.Services.Enquiry;

/// <summary>
/// Development and test stand-in for the legacy systems (D-ARC-01; never a real legacy call). Keys starting <c>LEG-</c> are
/// known: a policy answers an in-force summary, a claim an open one. <c>LEG-DOWN</c> throws and <c>LEG-SLOW</c> never answers,
/// so tests can drive the degraded path. Any other key is unknown to the legacy system.
/// </summary>
internal sealed class StubLegacyEnquiryAdapter(IClock clock) : ILegacyEnquiryAdapter
{
    public const string KnownPrefix = "LEG-";
    public const string Down = "LEG-DOWN";
    public const string Slow = "LEG-SLOW";
    public const string System = "LEGACY-STUB";

    public async Task<LegacyEnquirySummary?> GetSummaryAsync(LegacyEnquiryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Key.StartsWith(KnownPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        if (request.Key == Down)
        {
            throw new InvalidOperationException("The legacy system is down.");
        }

        if (request.Key == Slow)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }

        var now = clock.Now.ToDateTimeOffset();
        return request.ObjectType == "Claim"
            ? new LegacyEnquirySummary(System, now, "OPEN", "Collision", "Maria Papadopoulou", "2024-03-02", null, "1250.00", "EUR")
            : new LegacyEnquirySummary(System, now, "IN_FORCE", "Motor comprehensive", "Maria Papadopoulou", "2023-06-01", "2027-06-01", "480.00", "EUR");
    }
}

/// <summary>Binding of the legacy enquiry port.</summary>
public static class MigrationLegacyEnquiryAdapter
{
    /// <summary>
    /// Binds the stub outside Production only. In Production nothing is bound until a real adapter exists, so the enquiry answers
    /// its master marks with degraded true (fail closed).
    /// TODO(hardening): the real legacy read adapters and a WireMock-backed HTTP adapter for the local stack (D-ARC-01).
    /// </summary>
    public static IServiceCollection AddMigrationLegacyEnquiryAdapter(this IServiceCollection services, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(environment);
        if (!environment.IsProduction())
        {
            services.TryAddSingleton<ILegacyEnquiryAdapter, StubLegacyEnquiryAdapter>();
        }

        return services;
    }
}
