using CoreIns.Modules.Policy.Commands.PolicyMove;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Policy.Api;

/// <summary>REST facade of <c>pol.PolicyMove.execute</c> (contracts/openapi/pol.yaml): thin, the command runs through the pipeline.</summary>
[ApiController]
[Route("api/pol/v1")]
internal sealed class PolicyMoveController : ControllerBase
{
    public const string ExecutePermission = "pol.PolicyMove.execute";

    /// <summary>pol.PolicyMove.execute → 200 with the re-point map; <c>?dryRun=true</c> runs and rolls back.</summary>
    [HttpPost("policy-moves/execute")]
    [Authorize(Policy = ExecutePermission)]
    public async Task<IResult> ExecuteAsync(
        [FromBody] PolicyMoveExecuteRequest request, [FromServices] ICommandHandler<ExecutePolicyMove, PolicyMoveExecuteResponse> handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new ExecutePolicyMove(request), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error!, HttpContext);
    }
}
