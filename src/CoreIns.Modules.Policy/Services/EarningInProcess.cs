using CoreIns.Modules.Policy.Commands.Earning;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Policy.Services;

/// <summary>The in-process contract <see cref="IPolicyEarningService"/> (BO-POL-11).</summary>
internal sealed class PolicyEarningService(ComputeEarning compute, IClock clock, IOptions<PolicyOptions> options) : IPolicyEarningService
{
    public async Task<EarningComputeResponse> ComputeAsync(EarningComputeRequest request, ValidAt? validAt = null, Instant? knownAt = null, CancellationToken cancellationToken = default) =>
        InProcess.Unwrap(await compute.ExecuteAsync(request.TermId, InProcess.Valid(validAt, clock, options.Value), knownAt, request.IncludeDaily ?? false, cancellationToken).ConfigureAwait(false));
}

/// <summary>The in-process contract <see cref="IPolicyChargesService"/> (BO-POL-11).</summary>
internal sealed class PolicyChargesService(ReconcileCharges reconcile) : IPolicyChargesService
{
    public async Task<ChargesReconcileResponse> ReconcileAsync(ChargesReconcileRequest request, CancellationToken cancellationToken = default) =>
        InProcess.Unwrap(await reconcile.ExecuteAsync(request, cancellationToken).ConfigureAwait(false));
}
