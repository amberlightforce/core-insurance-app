using System.Text.Json;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.MigrationImport;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Finance.Api;

/// <summary>REST facade of <c>fin.Import.*</c> (BO-FIN-15; migration actor: Staff.MigrationManager, Platform.Admin): thin, commands through the pipeline.</summary>
[ApiController]
[Route("api/fin/v1/import")]
internal sealed class FinanceImportController : ControllerBase
{
    /// <summary>fin.Import.openingBalances (dry-run supported).</summary>
    [HttpPost("opening-balances")]
    [Authorize(Policy = "fin.Import.openingBalances")]
    public async Task<IResult> OpeningBalancesAsync([FromBody] JsonElement request, [FromServices] ICommandHandler<ImportOpeningBalances, ImportOpeningBalancesResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportOpeningBalances(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>fin.Import.ifrs17Groups.</summary>
    [HttpPost("ifrs17-groups")]
    [Authorize(Policy = "fin.Import.ifrs17Groups")]
    public async Task<IResult> Ifrs17GroupsAsync([FromBody] JsonElement request, [FromServices] ICommandHandler<ImportIfrs17Groups, ImportIfrs17GroupsResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportIfrs17Groups(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>fin.Import.earningBaseline (dry-run supported).</summary>
    [HttpPost("earning-baseline")]
    [Authorize(Policy = "fin.Import.earningBaseline")]
    public async Task<IResult> EarningBaselineAsync([FromBody] JsonElement request, [FromServices] ICommandHandler<ImportEarningBaseline, ImportEarningBaselineResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportEarningBaseline(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>fin.Import.lic.</summary>
    [HttpPost("lic")]
    [Authorize(Policy = "fin.Import.lic")]
    public async Task<IResult> LicAsync([FromBody] JsonElement request, [FromServices] ICommandHandler<ImportLic, ImportLicResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportLic(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>fin.Import.reverseBatch: idempotent; refused whole when any opening balance of the batch has activity.</summary>
    [HttpPost("reverse-batch")]
    [Authorize(Policy = "fin.Import.reverseBatch")]
    public async Task<IResult> ReverseBatchAsync([FromBody] ImportReverseBatchRequest request, [FromServices] ICommandHandler<ImportReverseBatch, ImportReverseBatchResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportReverseBatch(request.BatchId ?? Guid.Empty), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>fin.Import.convertCurrency: preview of the changeover (<c>{planId?, plan: {fromCurrency, toCurrency, rate}}</c>).</summary>
    [HttpPost("convert-currency")]
    [Authorize(Policy = "fin.Import.convertCurrency")]
    public async Task<IResult> ConvertCurrencyAsync([FromBody] JsonElement request, [FromServices] ICommandHandler<ImportConvertCurrency, ImportConvertCurrencyResponse> handler, CancellationToken cancellationToken)
    {
        JsonElement? plan = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("plan", out var p) ? p : null;
        return (await handler.HandleAsync(new ImportConvertCurrency(new ImportConvertCurrencyRequest(), plan), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }
}
