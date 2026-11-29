using CoreIns.Modules.Billing.Commands;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Billing.Api;

/// <summary>Permission names of the intermediary collection operations (<c>x-permission</c>), granted to roles in <c>Platform:Permissions</c>.</summary>
internal static class IntermediaryCollectionPermissions
{
    public const string Report = "bil.IntermediaryCollection.report";
    public const string ReportFile = "bil.IntermediaryCollection.reportFile";
}

/// <summary>
/// REST facade of the agency-bill collections (BO-BIL-15a): an intermediary reports the premiums it collected, as items or as a CSV file.
/// Both record money, so they are commands with an Idempotency-Key.
/// </summary>
[ApiController]
[Route("api/bil/v1/intermediary-collections")]
internal sealed class IntermediaryController : ControllerBase
{
    /// <summary>bil.IntermediaryCollection.report: report collected premiums as items.</summary>
    [HttpPost("report")]
    [Authorize(Policy = IntermediaryCollectionPermissions.Report)]
    public async Task<IResult> ReportAsync(
        [FromBody] IntermediaryCollectionReportRequest request,
        [FromServices] ICommandHandler<ReportIntermediaryCollection, IntermediaryCollectionReportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReportIntermediaryCollection(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.IntermediaryCollection.reportFile: report collected premiums as a CSV file.</summary>
    [HttpPost("report-file")]
    [Authorize(Policy = IntermediaryCollectionPermissions.ReportFile)]
    public async Task<IResult> ReportFileAsync(
        [FromBody] IntermediaryCollectionReportFileRequest request,
        [FromServices] ICommandHandler<ReportIntermediaryCollectionFile, IntermediaryCollectionReportFileResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReportIntermediaryCollectionFile(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
