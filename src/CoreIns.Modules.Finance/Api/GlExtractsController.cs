using CoreIns.Modules.Finance.Commands;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Finance.Api;

/// <summary>Permissions of the GL extract and group pack operations (the operations' <c>x-permission</c>).</summary>
internal static class GlExtractPermissions
{
    public const string Generate = "fin.GLExtract.generate";
    public const string Replay = "fin.GLExtract.replay";
    public const string Corrective = "fin.GLExtract.corrective";
    public const string Acknowledge = "fin.GLExtract.acknowledge";
    public const string List = "fin.GLExtract.list";
    public const string GroupPack = "fin.GroupPack.export";
}

/// <summary>REST facade of <c>fin.GLExtract.*</c> (BO-FIN-13, REQ-FIN-008, -261..-268): summarised GL files of locked periods, replay, corrective extracts after a reopen, acknowledgement.</summary>
[ApiController]
[Route("api/fin/v1/gl-extracts")]
internal sealed class GlExtractsController : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = GlExtractPermissions.List)]
    public async Task<IResult> ListAsync(
        [FromQuery] string? period, [FromQuery] string? target, [FromQuery] string? status, [FromQuery] string? cursor, [FromQuery] int? limit,
        [FromServices] GlExtractService service, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > FinanceHttp.MaxLimit)
        {
            return this.Problem(FinanceHttp.Invalid($"limit must be within 1..{FinanceHttp.MaxLimit}."));
        }

        return (await service.ListAsync(period, target, status, cursor, limit ?? FinanceHttp.DefaultLimit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    [HttpPost("generate")]
    [Authorize(Policy = GlExtractPermissions.Generate)]
    public async Task<IResult> GenerateAsync([FromBody] GLExtractGenerateRequest request, [FromServices] ICommandHandler<GenerateGlExtract, GLExtractGenerateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new GenerateGlExtract(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("replay")]
    [Authorize(Policy = GlExtractPermissions.Replay)]
    public async Task<IResult> ReplayAsync([FromBody] GLExtractReplayRequest request, [FromServices] ICommandHandler<ReplayGlExtract, GLExtractReplayResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReplayGlExtract(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("corrective")]
    [Authorize(Policy = GlExtractPermissions.Corrective)]
    public async Task<IResult> CorrectiveAsync([FromBody] GLExtractCorrectiveRequest request, [FromServices] ICommandHandler<CorrectiveGlExtract, GLExtractCorrectiveResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CorrectiveGlExtract(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("acknowledge")]
    [Authorize(Policy = GlExtractPermissions.Acknowledge)]
    public async Task<IResult> AcknowledgeAsync([FromBody] GLExtractAcknowledgeRequest request, [FromServices] ICommandHandler<AcknowledgeGlExtract, GLExtractAcknowledgeResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new AcknowledgeGlExtract(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>fin.GroupPack.export</c> (BO-FIN-13, REQ-FIN-006, -210): the presentation-currency pack of a locked period.</summary>
[ApiController]
[Route("api/fin/v1/group-pack")]
internal sealed class GroupPackController : ControllerBase
{
    [HttpPost("export")]
    [Authorize(Policy = GlExtractPermissions.GroupPack)]
    public async Task<IResult> ExportAsync([FromBody] GroupPackExportRequest request, [FromServices] ICommandHandler<ExportGroupPack, GroupPackExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportGroupPack(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
