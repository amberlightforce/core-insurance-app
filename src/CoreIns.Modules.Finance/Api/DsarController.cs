using CoreIns.Modules.Finance.Commands;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Finance.Api;

/// <summary>Permissions of the FIN subject-rights operations (the operations' <c>x-permission</c>).</summary>
internal static class DsarPermissions
{
    public const string Export = "fin.Dsar.export";
    public const string Restrict = "fin.Dsar.restrict";
}

/// <summary>REST facade of <c>fin.Dsar.*</c> (BO-FIN-16, REQ-FIN-290): export and restriction of a data subject's ledger records. FIN records are statutory, so nothing is erased.</summary>
[ApiController]
[Route("api/fin/v1/dsar")]
internal sealed class DsarController : ControllerBase
{
    [HttpPost("export")]
    [Authorize(Policy = DsarPermissions.Export)]
    public async Task<IResult> ExportAsync([FromBody] DsarExportRequest request, [FromServices] ICommandHandler<ExportDsar, DsarExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportDsar(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("restrict")]
    [Authorize(Policy = DsarPermissions.Restrict)]
    public async Task<IResult> RestrictAsync([FromBody] DsarRestrictRequest request, [FromServices] ICommandHandler<RestrictDsar, DsarRestrictResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RestrictDsar(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
