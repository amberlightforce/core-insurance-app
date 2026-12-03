using CoreIns.Modules.Policy.Commands.Import;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Policy.Api;

/// <summary>REST facade of <c>pol.Import.*</c> (BO-POL-12; migration actor: Staff.MigrationManager, Platform.Admin): thin, commands through the pipeline.</summary>
[ApiController]
[Route("api/pol/v1/import")]
internal sealed class ImportController : ControllerBase
{
    /// <summary>pol.Import.policy (dry-run supported).</summary>
    [HttpPost("policy")]
    [Authorize(Policy = "pol.Import.policy")]
    public async Task<IResult> PolicyAsync([FromBody] ImportPolicyRequest request, [FromServices] ICommandHandler<ImportPolicy, ImportPolicyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportPolicy(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pol.Import.term (dry-run supported): the renewal term of a legacy policy.</summary>
    [HttpPost("term")]
    [Authorize(Policy = "pol.Import.term")]
    public async Task<IResult> TermAsync([FromBody] ImportTermRequest request, [FromServices] ICommandHandler<ImportTerm, ImportTermResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportTerm(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pol.Import.reverse (dry-run supported): named reversal of imported policies, per-object outcome.</summary>
    [HttpPost("reverse")]
    [Authorize(Policy = "pol.Import.reverse")]
    public async Task<IResult> ReverseAsync([FromBody] ImportReverseRequest request, [FromServices] ICommandHandler<ImportReverse, ImportReverseResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportReverse(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>pol.Import.convertCurrency: preview of the changeover on the charge lines (nothing is applied).</summary>
    [HttpPost("convert-currency")]
    [Authorize(Policy = "pol.Import.convertCurrency")]
    public async Task<IResult> ConvertCurrencyAsync([FromBody] ImportConvertCurrencyRequest request, [FromServices] ICommandHandler<ImportConvertCurrency, ImportConvertCurrencyResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ImportConvertCurrency(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
