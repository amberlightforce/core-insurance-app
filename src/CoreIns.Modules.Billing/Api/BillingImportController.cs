using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.MigrationImport;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Billing.Api;

/// <summary>
/// REST facade of <c>bil.Import.*</c> (migration service actor) and <c>bil.Dsar.*</c> (admin): thin, commands through the pipeline (BO-BIL-18).
/// </summary>
[ApiController]
[Route("api/bil/v1")]
internal sealed class BillingImportController : ControllerBase
{
    /// <summary>bil.Import.reverse (dry-run supported).</summary>
    [HttpPost("import/reverse")]
    [Authorize(Policy = "bil.Import.reverse")]
    public async Task<IResult> ReverseAsync([FromBody] ImportReverseRequest request, [FromServices] ICommandHandler<ImportReverse, ImportReverseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportReverse(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Import.convertCurrency (a plan report; dry-run supported).</summary>
    [HttpPost("import/convert-currency")]
    [Authorize(Policy = "bil.Import.convertCurrency")]
    public async Task<IResult> ConvertCurrencyAsync(
        [FromBody] ImportConvertCurrencyRequest request, [FromServices] ICommandHandler<ImportConvertCurrency, ImportConvertCurrencyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportConvertCurrency(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Dsar.export.</summary>
    [HttpPost("dsar/export")]
    [Authorize(Policy = "bil.Dsar.export")]
    public async Task<IResult> ExportAsync([FromBody] DsarExportRequest request, [FromServices] ICommandHandler<DsarExport, DsarExportResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DsarExport(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Dsar.restrict.</summary>
    [HttpPost("dsar/restrict")]
    [Authorize(Policy = "bil.Dsar.restrict")]
    public async Task<IResult> RestrictAsync([FromBody] DsarRestrictRequest request, [FromServices] ICommandHandler<DsarRestrict, DsarRestrictResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DsarRestrict(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>bil.Dsar.erase.</summary>
    [HttpPost("dsar/erase")]
    [Authorize(Policy = "bil.Dsar.erase")]
    public async Task<IResult> EraseAsync([FromBody] DsarEraseRequest request, [FromServices] ICommandHandler<DsarErase, DsarEraseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new DsarErase(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
