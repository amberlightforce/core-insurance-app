using CoreIns.Modules.Rating.Commands;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Rating.Api;

/// <summary>REST facade of <c>rat.LegacyRating.import</c> (BO-RAT-13; migration actor: Staff.MigrationManager, Platform.Admin). Thin: the command runs through the pipeline.</summary>
[ApiController]
[Route("api/rat/v1/legacy-ratings")]
internal sealed class LegacyRatingController : ControllerBase
{
    /// <summary>rat.LegacyRating.import (dry-run supported).</summary>
    [HttpPost("import")]
    [Authorize(Policy = "rat.LegacyRating.import")]
    public async Task<IResult> ImportAsync([FromBody] LegacyRatingImportRequest request, [FromServices] ICommandHandler<ImportLegacyRatings, LegacyRatingImportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportLegacyRatings(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>REST facade of <c>rat.Dsar.export</c> (BO-RAT-13): the data subject's worksheets, read only.</summary>
[ApiController]
[Route("api/rat/v1/dsar")]
internal sealed class DsarController : ControllerBase
{
    [HttpPost("export")]
    [Authorize(Policy = "rat.Dsar.export")]
    public async Task<IResult> ExportAsync([FromBody] DsarExportRequest request, [FromServices] ICommandHandler<ExportDsar, DsarExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ExportDsar(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
