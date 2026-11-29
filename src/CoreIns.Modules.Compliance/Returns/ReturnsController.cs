using CoreIns.Modules.Compliance.Api;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Compliance.Returns;

/// <summary>REST facade of <c>cmp.AnnualReturn.*</c> and <c>cmp.EnfiaConfirmation.*</c> (contracts/openapi/cmp.yaml): thin, commands go through the pipeline.</summary>
[ApiController]
#pragma warning disable CA1822 // Not static: ASP.NET does not route static controller methods.
internal sealed class ReturnsController : ControllerBase
{
    private async Task<IResult> RunHandler<TCommand, TResponse>(TCommand command, ICommandHandler<TCommand, TResponse> handler, CancellationToken ct)
        where TCommand : ICommand<TResponse> =>
        (await handler.HandleAsync(command, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/annual-returns/generate")]
    [Authorize(Policy = "cmp.AnnualReturn.generate")]
    public Task<IResult> GenerateAnnualReturnAsync([FromBody] AnnualReturnGenerateRequest request, [FromServices] ICommandHandler<GenerateAnnualReturn, AnnualReturnGenerateResponse> handler, CancellationToken ct) =>
        RunHandler(new GenerateAnnualReturn(request), handler, ct);

    [HttpPost("api/cmp/v1/annual-returns/validate")]
    [Authorize(Policy = "cmp.AnnualReturn.validate")]
    public Task<IResult> ValidateAnnualReturnAsync([FromBody] AnnualReturnValidateRequest request, [FromServices] ICommandHandler<ValidateAnnualReturn, AnnualReturnValidateResponse> handler, CancellationToken ct) =>
        RunHandler(new ValidateAnnualReturn(request), handler, ct);

    [HttpPost("api/cmp/v1/annual-returns/approve")]
    [Authorize(Policy = "cmp.AnnualReturn.approve")]
    public Task<IResult> ApproveAnnualReturnAsync([FromBody] AnnualReturnApproveRequest request, [FromServices] ICommandHandler<ApproveAnnualReturn, AnnualReturnApproveResponse> handler, CancellationToken ct) =>
        RunHandler(new ApproveAnnualReturn(request), handler, ct);

    [HttpPost("api/cmp/v1/annual-returns/submit")]
    [Authorize(Policy = "cmp.AnnualReturn.submit")]
    public Task<IResult> SubmitAnnualReturnAsync([FromBody] AnnualReturnSubmitRequest request, [FromServices] ICommandHandler<SubmitAnnualReturn, AnnualReturnSubmitResponse> handler, CancellationToken ct) =>
        RunHandler(new SubmitAnnualReturn(request), handler, ct);

    [HttpPost("api/cmp/v1/annual-returns/record-receipt")]
    [Authorize(Policy = "cmp.AnnualReturn.recordReceipt")]
    public Task<IResult> RecordAnnualReturnReceiptAsync([FromBody] AnnualReturnRecordReceiptRequest request, [FromServices] ICommandHandler<RecordAnnualReturnReceipt, AnnualReturnRecordReceiptResponse> handler, CancellationToken ct) =>
        RunHandler(new RecordAnnualReturnReceipt(request), handler, ct);

    [HttpPost("api/cmp/v1/annual-returns/amend")]
    [Authorize(Policy = "cmp.AnnualReturn.amend")]
    public Task<IResult> AmendAnnualReturnAsync([FromBody] AnnualReturnAmendRequest request, [FromServices] ICommandHandler<AmendAnnualReturn, AnnualReturnAmendResponse> handler, CancellationToken ct) =>
        RunHandler(new AmendAnnualReturn(request), handler, ct);

    [HttpPost("api/cmp/v1/enfia-confirmations/import")]
    [Authorize(Policy = "cmp.EnfiaConfirmation.import")]
    public Task<IResult> ImportEnfiaConfirmationsAsync([FromBody] EnfiaConfirmationImportRequest request, [FromServices] ICommandHandler<ImportEnfiaConfirmations, EnfiaConfirmationImportResponse> handler, CancellationToken ct) =>
        RunHandler(new ImportEnfiaConfirmations(request), handler, ct);

    [HttpPost("api/cmp/v1/enfia-confirmations/propose")]
    [Authorize(Policy = "cmp.EnfiaConfirmation.propose")]
    public Task<IResult> ProposeEnfiaConfirmationsAsync([FromBody] EnfiaConfirmationProposeRequest request, [FromServices] ICommandHandler<ProposeEnfiaConfirmations, EnfiaConfirmationProposeResponse> handler, CancellationToken ct) =>
        RunHandler(new ProposeEnfiaConfirmations(request), handler, ct);

    [HttpPost("api/cmp/v1/enfia-confirmations/decide")]
    [Authorize(Policy = "cmp.EnfiaConfirmation.decide")]
    public Task<IResult> DecideEnfiaConfirmationsAsync([FromBody] EnfiaConfirmationDecideRequest request, [FromServices] ICommandHandler<DecideEnfiaConfirmations, EnfiaConfirmationDecideResponse> handler, CancellationToken ct) =>
        RunHandler(new DecideEnfiaConfirmations(request), handler, ct);

    [HttpPost("api/cmp/v1/enfia-confirmations/transmit")]
    [Authorize(Policy = "cmp.EnfiaConfirmation.transmit")]
    public Task<IResult> TransmitEnfiaConfirmationsAsync([FromBody] EnfiaConfirmationTransmitRequest request, [FromServices] ICommandHandler<TransmitEnfiaConfirmations, EnfiaConfirmationTransmitResponse> handler, CancellationToken ct) =>
        RunHandler(new TransmitEnfiaConfirmations(request), handler, ct);

    [HttpGet("api/cmp/v1/annual-returns/query")]
    [Authorize(Policy = "cmp.AnnualReturn.query")]
    public async Task<IResult> QueryAsync(
        [FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] string? status, [FromQuery] string? returnType, [FromQuery] string? referencePeriod,
        [FromServices] AnnualReturnEngine engine, CancellationToken ct)
    {
        var (items, next, take) = await engine.QueryAsync(cursor, limit, status, returnType, referencePeriod, ct).ConfigureAwait(false);
        return Results.Ok(new AnnualReturnQueryPage { Items = items, NextCursor = next, Limit = take });
    }

    [HttpGet("api/cmp/v1/annual-returns/{id}/lines")]
    [Authorize(Policy = "cmp.AnnualReturn.lines")]
    public async Task<IResult> LinesAsync(string id, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] AnnualReturnEngine engine, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var guid))
        {
            return HttpResults.Problem(DomainError.Of(ModuleCode.CMP, "NOT-FOUND", "The annual return does not exist in your legal entity."), HttpContext);
        }

        var result = await engine.LinesAsync(guid, cursor, limit, ct).ConfigureAwait(false);
        return result.IsFailure
            ? HttpResults.Problem(result.Error!, HttpContext)
            : Results.Ok(new AnnualReturnLinePage { Items = result.Value.Items, NextCursor = result.Value.Next, Limit = result.Value.Limit });
    }

    [HttpGet("api/cmp/v1/annual-returns/{id}")]
    [Authorize(Policy = "cmp.AnnualReturn.get")]
    public async Task<IResult> GetAsync(string id, [FromServices] AnnualReturnEngine engine, CancellationToken ct)
    {
        var found = Guid.TryParse(id, out var guid) ? await engine.FindViewAsync(guid, ct).ConfigureAwait(false) : null;
        return found is null
            ? HttpResults.Problem(DomainError.Of(ModuleCode.CMP, "NOT-FOUND", "The annual return does not exist in your legal entity."), HttpContext)
            : Results.Ok(new AnnualReturnGetResponse { AnnualReturn = found });
    }

    [HttpGet("api/cmp/v1/enfia-confirmations/query")]
    [Authorize(Policy = "cmp.EnfiaConfirmation.query")]
    public async Task<IResult> EnfiaQueryAsync(
        [FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] string? status, [FromQuery] string? referenceYear, [FromQuery] string? batchId,
        [FromServices] EnfiaEngine engine, CancellationToken ct)
    {
        var (items, next, take) = await engine.QueryAsync(cursor, limit, status, referenceYear, batchId, ct).ConfigureAwait(false);
        return Results.Ok(new EnfiaConfirmationQueryPage { Items = items, NextCursor = next, Limit = take });
    }
}
