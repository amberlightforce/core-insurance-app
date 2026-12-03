using CoreIns.Modules.Policy.Commands.Dsar;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Policy.Api;

/// <summary>REST facade of <c>pol.Dsar.*</c> (BO-POL-12, REQ-POL-338/339): export and restriction of a data subject's policy records. Policy records are statutory, so nothing is erased.</summary>
[ApiController]
[Route("api/pol/v1/dsar")]
internal sealed class DsarController : ControllerBase
{
    [HttpPost("export")]
    [Authorize(Policy = "pol.Dsar.export")]
    public async Task<IResult> ExportAsync([FromBody] DsarExportRequest request, [FromServices] ICommandHandler<ExportDsar, DsarExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportDsar(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("restrict")]
    [Authorize(Policy = "pol.Dsar.restrict")]
    public async Task<IResult> RestrictAsync([FromBody] DsarRestrictRequest request, [FromServices] ICommandHandler<RestrictDsar, DsarRestrictResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RestrictDsar(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
