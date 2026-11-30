using CoreIns.Modules.Policy.Commands.Earning;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Policy.Api;

/// <summary>REST facade of <c>pol.Earning.compute</c> and <c>pol.Charges.reconcile</c> (BO-POL-11): read-only queries.</summary>
[ApiController]
[Route("api/pol/v1")]
internal sealed class EarningController : ControllerBase
{
    /// <summary>pol.Earning.compute: <c>validAt</c> is the as-of day (the PRD's asOf), <c>knownAt</c> the record time; both default to now.</summary>
    [HttpPost("earning/compute")]
    [Authorize(Policy = "pol.Earning.compute")]
    public async Task<IResult> ComputeAsync(
        [FromBody] EarningComputeRequest request, [FromQuery] string? validAt, [FromQuery] string? knownAt, [FromServices] ComputeEarning compute, CancellationToken cancellationToken)
    {
        if (!PolicyQueryContext.TryOptionalTime(HttpContext.RequestServices, validAt, knownAt, out var valid, out var known))
        {
            return HttpResults.Problem(PolicyQueryContext.BadTime(), HttpContext);
        }

        var result = await compute.ExecuteAsync(request.TermId, valid, known, request.IncludeDaily ?? false, cancellationToken).ConfigureAwait(false);
        return result.ToHttpResult(HttpContext);
    }

    /// <summary>pol.Charges.reconcile.</summary>
    [HttpPost("charges/reconcile")]
    [Authorize(Policy = "pol.Charges.reconcile")]
    public async Task<IResult> ReconcileAsync([FromBody] ChargesReconcileRequest request, [FromServices] ReconcileCharges reconcile, CancellationToken cancellationToken) =>
        (await reconcile.ExecuteAsync(request, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
