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

/// <summary>Permissions of the FX operations (the operations' <c>x-permission</c>).</summary>
internal static class FxPermissions
{
    public const string Revalue = "fin.Fx.revalue";
    public const string Translate = "fin.Fx.translate";
    public const string Runs = "fin.Fx.runs";
    public const string RecordRate = "fin.Fx.recordRate";
    public const string Rates = "fin.Fx.rates";
}

/// <summary>REST facade of <c>fin.Fx.*</c> (BO-FIN-12, REQ-FIN-006, -205..-211): revaluation of foreign-currency monetary balances, translation to the presentation currency, the run list and the stored rates.</summary>
[ApiController]
[Route("api/fin/v1/fx")]
internal sealed class FxController : ControllerBase
{
    [HttpPost("revalue")]
    [Authorize(Policy = FxPermissions.Revalue)]
    public async Task<IResult> RevalueAsync([FromBody] FxRevalueRequest request, [FromServices] ICommandHandler<RevalueFx, FxRevalueResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RevalueFx(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("translate")]
    [Authorize(Policy = FxPermissions.Translate)]
    public async Task<IResult> TranslateAsync([FromBody] FxTranslateRequest request, [FromServices] ICommandHandler<TranslateFx, FxTranslateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new TranslateFx(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("runs")]
    [Authorize(Policy = FxPermissions.Runs)]
    public async Task<IResult> RunsAsync([FromQuery] string? kind, [FromQuery] string? period, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] FxService service, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > FinanceHttp.MaxLimit)
        {
            return this.Problem(FinanceHttp.Invalid($"limit must be within 1..{FinanceHttp.MaxLimit}."));
        }

        return (await service.RunsAsync(kind, period, cursor, limit ?? FinanceHttp.DefaultLimit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    [HttpPost("rates")]
    [Authorize(Policy = FxPermissions.RecordRate)]
    public async Task<IResult> RecordRateAsync([FromBody] FxRecordRateRequest request, [FromServices] ICommandHandler<RecordFxRate, FxRecordRateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RecordFxRate(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("rates")]
    [Authorize(Policy = FxPermissions.Rates)]
    public async Task<IResult> RatesAsync([FromQuery] string? baseCurrency, [FromQuery] string? rateType, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] FxRateSource service, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > FinanceHttp.MaxLimit)
        {
            return this.Problem(FinanceHttp.Invalid($"limit must be within 1..{FinanceHttp.MaxLimit}."));
        }

        return (await service.ListAsync(baseCurrency, rateType, cursor, limit ?? FinanceHttp.DefaultLimit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }
}
