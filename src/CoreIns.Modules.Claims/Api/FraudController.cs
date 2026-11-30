using CoreIns.Modules.Claims.Commands;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Claims.Api;

/// <summary>REST facade of <c>clm.Fraud.score</c> (BO-CLM-11).</summary>
[ApiController]
[Route("api/clm/v1/fraud")]
internal sealed class FraudController : ControllerBase
{
    /// <summary>clm.Fraud.score: indicators, band and SIU case data of one claim (REQ-CLM-201..209).</summary>
    [HttpPost("score")]
    [Authorize(Policy = ClaimsPermissions.FraudScore)]
    public async Task<IResult> ScoreAsync(
        [FromBody] FraudScoreRequest request, [FromServices] ICommandHandler<ScoreFraud, FraudScoreResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ScoreFraud(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>clm.Siu.conclude</c> (BO-CLM-11 follow-up).</summary>
[ApiController]
[Route("api/clm/v1/siu")]
internal sealed class SiuController : ControllerBase
{
    /// <summary>clm.Siu.conclude: concludes the open SIU case and releases (or keeps) the payment hold.</summary>
    [HttpPost("conclude")]
    [Authorize(Policy = ClaimsPermissions.SiuConclude)]
    public async Task<IResult> ConcludeAsync(
        [FromBody] SiuConcludeRequest request, [FromServices] ICommandHandler<ConcludeSiu, SiuConcludeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ConcludeSiu(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
