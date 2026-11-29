using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Platform.Retention;

/// <summary>
/// REST facade of the retention catalogue, legal holds and the platform's data-subject operations (BO-PLT-07):
/// <c>plt.Retention.*</c>, <c>plt.LegalHold.*</c>, <c>plt.Erasure.execute</c>, <c>plt.Subject.export</c>, <c>plt.Ror.export</c>.
/// Permissions are granted in <c>permissions/plt.json</c>.
/// </summary>
[ApiController]
[Route("api/plt/v1")]
internal sealed class RetentionController : ControllerBase
{
    /// <summary>plt.Retention.registerDataset (<c>?dryRun=true</c> supported).</summary>
    [HttpPost("retention/register-dataset")]
    [Authorize(Policy = "plt.Retention.registerDataset")]
    public async Task<IResult> RegisterDatasetAsync(
        [FromBody] RetentionRegisterDatasetRequest body, [FromServices] ICommandHandler<RegisterDataset, RetentionRegisterDatasetResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RegisterDataset(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Retention.schedule: read, request the change, or record the approved change.</summary>
    [HttpPost("retention/schedule")]
    [Authorize(Policy = "plt.Retention.schedule")]
    public async Task<IResult> ScheduleAsync(
        [FromBody] RetentionScheduleRequest body, [FromServices] ICommandHandler<ScheduleRetention, RetentionScheduleResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ScheduleRetention(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Retention.runs.</summary>
    [HttpGet("retention/runs")]
    [Authorize(Policy = "plt.Retention.runs")]
    public async Task<IResult> RunsAsync(
        [FromQuery] string? status, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] RetentionQueries queries, CancellationToken cancellationToken) =>
        (await queries.RunsAsync(status, cursor, limit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.LegalHold.apply.</summary>
    [HttpPost("legal-holds/apply")]
    [Authorize(Policy = "plt.LegalHold.apply")]
    public async Task<IResult> ApplyAsync(
        [FromBody] LegalHoldApplyRequest body, [FromServices] ICommandHandler<ApplyHold, LegalHoldApplyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ApplyHold(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.LegalHold.release.</summary>
    [HttpPost("legal-holds/release")]
    [Authorize(Policy = "plt.LegalHold.release")]
    public async Task<IResult> ReleaseAsync(
        [FromBody] LegalHoldReleaseRequest body, [FromServices] ICommandHandler<ReleaseHold, LegalHoldReleaseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReleaseHold(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.LegalHold.check: a read; is the party or object under an active hold.</summary>
    [HttpPost("legal-holds/check")]
    [Authorize(Policy = "plt.LegalHold.check")]
    public async Task<IResult> CheckAsync([FromBody] LegalHoldCheckRequest body, [FromServices] HoldQueries queries, CancellationToken cancellationToken) =>
        (await queries.CheckAsync(body, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Erasure.execute (<c>?dryRun=true</c> calls no participant).</summary>
    [HttpPost("erasure/execute")]
    [Authorize(Policy = "plt.Erasure.execute")]
    public async Task<IResult> ExecuteErasureAsync(
        [FromBody] ErasureExecuteRequest body, [FromServices] ICommandHandler<ExecuteErasure, ErasureExecuteResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExecuteErasure(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Subject.export.</summary>
    [HttpPost("subject/export")]
    [Authorize(Policy = "plt.Subject.export")]
    public async Task<IResult> ExportSubjectAsync(
        [FromBody] SubjectExportRequest body, [FromServices] ICommandHandler<ExportSubject, SubjectExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportSubject(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Ror.export.</summary>
    [HttpPost("ror/export")]
    [Authorize(Policy = "plt.Ror.export")]
    public async Task<IResult> ExportRorAsync(
        [FromBody] RorExportRequest body, [FromServices] ICommandHandler<ExportRor, RorExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportRor(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
