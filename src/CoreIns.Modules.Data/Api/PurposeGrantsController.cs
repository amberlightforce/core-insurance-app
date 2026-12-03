using CoreIns.Modules.Data.Commands;
using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Data.Api;

/// <summary>REST facade of the purpose grants (BO-DAT-07; contracts/openapi/dat.yaml).</summary>
[ApiController]
internal sealed class PurposeGrantsController : ControllerBase
{
    /// <summary>dat.PurposeGrant.request.</summary>
    [HttpPost("api/dat/v1/purpose-grants/request")]
    [Authorize(Policy = "dat.PurposeGrant.request")]
    public async Task<IResult> RequestAsync([FromBody] PurposeGrantRequestRequest request, [FromServices] ICommandHandler<RequestPurposeGrant, PurposeGrantRequestResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RequestPurposeGrant(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>dat.PurposeGrant.decide: a second person approves or rejects.</summary>
    [HttpPost("api/dat/v1/purpose-grants/decide")]
    [Authorize(Policy = "dat.PurposeGrant.decide")]
    public async Task<IResult> DecideAsync([FromBody] PurposeGrantDecideRequest request, [FromServices] ICommandHandler<DecidePurposeGrant, PurposeGrantDecideResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DecidePurposeGrant(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>dat.PurposeGrant.revoke.</summary>
    [HttpPost("api/dat/v1/purpose-grants/revoke")]
    [Authorize(Policy = "dat.PurposeGrant.revoke")]
    public async Task<IResult> RevokeAsync([FromBody] PurposeGrantRevokeRequest request, [FromServices] ICommandHandler<RevokePurposeGrant, PurposeGrantRevokeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RevokePurposeGrant(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
