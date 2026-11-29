using System.Collections.Concurrent;
using CoreIns.Modules.Market.Contracts.Spi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Compliance.Bureau;

/// <summary>
/// Development and test stand-in for the motor bureau (SPI 7 <see cref="IBureauAdapter"/>): acknowledges every report with a
/// reference, idempotent on the caller's key, and rejects plates starting with <c>ZZZ</c> so tests can drive a rejection.
/// Never bound in Production (fail closed, as the bank-file store and the malware scanner).
/// </summary>
internal sealed class StubBureauAdapter : IBureauAdapter
{
    public const string RejectedPrefix = "ZZZ";

    private readonly ConcurrentDictionary<string, BureauReportResult> _byKey = new(StringComparer.Ordinal);

    /// <summary>Number of distinct reports the stub has accepted (a replay with the same key does not count).</summary>
    public int Reports => _byKey.Count;

    /// <summary>Calls received, replays included.</summary>
    public int Calls { get; private set; }

    public Task<BureauReportResult> ReportAsync(BureauPolicyEvent policyEvent, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policyEvent);
        Calls++;
        var result = _byKey.GetOrAdd(idempotencyKey, key => policyEvent.VehiclePlate.StartsWith(RejectedPrefix, StringComparison.Ordinal)
            ? new BureauReportResult(BureauReportStatus.Rejected, null, [new SpiError(SpiErrorCategory.Validation, "BUREAU-PLATE-INVALID", "plate")])
            : new BureauReportResult(BureauReportStatus.Reported, "STUB-" + key[^Math.Min(12, key.Length)..], []));
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<BureauDifference>> ReconcileAsync(DateOnly periodStart, DateOnly periodEnd, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BureauDifference>>([]);
}

/// <summary>Binding of the bureau adapter port (the Host calls it next to the other adapters).</summary>
public static class ComplianceBureauAdapters
{
    /// <summary>
    /// Binds the stub outside Production only. In Production nothing is bound until a real adapter exists: facts stay PENDING,
    /// retransmit and reconcile answer CMP-ERR-TRANSPORT-UNAVAILABLE, and the unverified manual file is refused.
    /// TODO(hardening): the real bureau adapter (OQ-017: channel, message layout and deadline are unverified); a WireMock-backed HTTP adapter for the local stack.
    /// </summary>
    public static IServiceCollection AddComplianceBureauAdapter(this IServiceCollection services, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(environment);
        if (!environment.IsProduction())
        {
            services.AddSingleton<StubBureauAdapter>();
            services.AddSingleton<IBureauAdapter>(sp => sp.GetRequiredService<StubBureauAdapter>());
        }

        return services;
    }
}
