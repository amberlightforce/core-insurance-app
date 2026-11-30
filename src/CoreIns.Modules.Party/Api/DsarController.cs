using CoreIns.Platform.Errors;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Party.MigrationImport;
using CoreIns.Modules.Party.Services.Dsar;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Party.Api;

/// <summary>
/// REST facade of <c>pty.Dsar.*</c> (CMP fan-out and the DPO) and <c>pty.Import.reverse</c> (migration service actor): thin, commands through
/// the pipeline (BO-PTY-14). The party master is restrict-only: erasure anonymises the non-primary contact points and restricts the rest.
/// </summary>
[ApiController]
[Route("api/pty/v1")]
internal sealed class DsarController : ControllerBase
{
    /// <summary>pty.Dsar.export.</summary>
    [HttpPost("dsar/export")]
    [Authorize(Policy = "pty.Dsar.export")]
    public async Task<IResult> ExportAsync([FromBody] DsarExportRequest request, [FromServices] ICommandHandler<DsarExport, DsarExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DsarExport(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pty.Dsar.evaluateErasure (dry-run supported).</summary>
    [HttpPost("dsar/evaluate-erasure")]
    [Authorize(Policy = "pty.Dsar.evaluateErasure")]
    public async Task<IResult> EvaluateErasureAsync(
        [FromBody] DsarEvaluateErasureRequest request, [FromServices] ICommandHandler<DsarEvaluateErasure, DsarEvaluateErasureResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DsarEvaluateErasure(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pty.Dsar.restrict.</summary>
    [HttpPost("dsar/restrict")]
    [Authorize(Policy = "pty.Dsar.restrict")]
    public async Task<IResult> RestrictAsync([FromBody] DsarRestrictRequest request, [FromServices] ICommandHandler<DsarRestrict, DsarRestrictResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DsarRestrict(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pty.Dsar.liftRestriction.</summary>
    [HttpPost("dsar/lift-restriction")]
    [Authorize(Policy = "pty.Dsar.liftRestriction")]
    public async Task<IResult> LiftRestrictionAsync(
        [FromBody] DsarLiftRestrictionRequest request, [FromServices] ICommandHandler<DsarLiftRestriction, DsarLiftRestrictionResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DsarLiftRestriction(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pty.Import.reverse (dry-run supported).</summary>
    [HttpPost("import/reverse")]
    [Authorize(Policy = "pty.Import.reverse")]
    public async Task<IResult> ReverseAsync([FromBody] ImportReverseRequest request, [FromServices] ICommandHandler<ImportReverse, ImportReverseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportReverse(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
