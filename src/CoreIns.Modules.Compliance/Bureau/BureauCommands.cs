using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Compliance.Api;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Compliance.Bureau;

internal sealed record RetransmitBureauFacts(BureauRetransmitRequest Request) : ICommand<BureauRetransmitResponse>;

internal sealed record GenerateBureauManualFile(BureauManualFileGenerateRequest Request) : ICommand<BureauManualFileGenerateResponse>;

internal sealed record RecordBureauManualFileResponse(BureauManualFileRecordResponseRequest Request) : ICommand<BureauManualFileRecordResponseResponse>;

internal sealed record HandOverBureauRecords(BureauHandoverRequest Request) : ICommand<JsonElement>;

internal static class BureauJson
{
    public static JsonElement ToElement(JsonNode node) => JsonSerializer.SerializeToElement(node, SharedKernelJson.Options);
}

internal sealed class RetransmitBureauFactsHandler(BureauEngine engine) : ICommandHandler<RetransmitBureauFacts, BureauRetransmitResponse>
{
    public async Task<Result<BureauRetransmitResponse>> HandleAsync(RetransmitBureauFacts command, CancellationToken cancellationToken)
    {
        var result = await engine.RetransmitAsync(command.Request.FactIds, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? new BureauRetransmitResponse { Submission = BureauJson.ToElement(result.Value.Submission), Breaks = BureauJson.ToElement(result.Value.Breaks) } : result.Error!;
    }
}

internal sealed class GenerateBureauManualFileHandler(BureauEngine engine) : ICommandHandler<GenerateBureauManualFile, BureauManualFileGenerateResponse>
{
    public async Task<Result<BureauManualFileGenerateResponse>> HandleAsync(GenerateBureauManualFile command, CancellationToken cancellationToken)
    {
        var result = await engine.GenerateManualFileAsync(command.Request.FactIds, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? new BureauManualFileGenerateResponse { Submission = BureauJson.ToElement(result.Value.Submission), Breaks = BureauJson.ToElement(result.Value.Breaks) } : result.Error!;
    }
}

internal sealed class RecordBureauManualFileResponseHandler(BureauEngine engine)
    : ICommandHandler<RecordBureauManualFileResponse, BureauManualFileRecordResponseResponse>
{
    public async Task<Result<BureauManualFileRecordResponseResponse>> HandleAsync(RecordBureauManualFileResponse command, CancellationToken cancellationToken)
    {
        var result = await engine.RecordFileResponseAsync(command.Request.File, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? new BureauManualFileRecordResponseResponse { Submission = BureauJson.ToElement(result.Value.Submission), Breaks = BureauJson.ToElement(result.Value.Breaks) } : result.Error!;
    }
}

internal sealed class HandOverBureauRecordsHandler(BureauEngine engine) : ICommandHandler<HandOverBureauRecords, JsonElement>
{
    public async Task<Result<JsonElement>> HandleAsync(HandOverBureauRecords command, CancellationToken cancellationToken)
    {
        var result = await engine.HandoverAsync(command.Request.LegacyRecords, command.Request.HandOverDates, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? BureauJson.ToElement(result.Value) : result.Error!;
    }
}

internal sealed class RetransmitBureauFactsAuditor : ICommandAuditor<RetransmitBureauFacts, BureauRetransmitResponse>
{
    public CommandAuditFacts Describe(RetransmitBureauFacts command, Result<BureauRetransmitResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { facts = command.Request.FactIds?.Count ?? 0, ok = result?.IsSuccess }) };
}

internal sealed class GenerateBureauManualFileAuditor : ICommandAuditor<GenerateBureauManualFile, BureauManualFileGenerateResponse>
{
    public CommandAuditFacts Describe(GenerateBureauManualFile command, Result<BureauManualFileGenerateResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { facts = command.Request.FactIds?.Count ?? 0, ok = result?.IsSuccess }) };
}

internal sealed class RecordBureauManualFileResponseAuditor : ICommandAuditor<RecordBureauManualFileResponse, BureauManualFileRecordResponseResponse>
{
    public CommandAuditFacts Describe(RecordBureauManualFileResponse command, Result<BureauManualFileRecordResponseResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { ok = result?.IsSuccess }) };
}

internal sealed class HandOverBureauRecordsAuditor : ICommandAuditor<HandOverBureauRecords, JsonElement>
{
    public CommandAuditFacts Describe(HandOverBureauRecords command, Result<JsonElement>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { ok = result?.IsSuccess }) };
}

/// <summary>REST facade of <c>cmp.Bureau.*</c> and <c>cmp.BureauManualFile.*</c> (contracts/openapi/cmp.yaml, BO-CMP-08).</summary>
[ApiController]
#pragma warning disable CA1822 // Not static: ASP.NET does not route static controller methods.
internal sealed class BureauController : ControllerBase
{
    private async Task<IResult> RunHandler<TCommand, TResponse>(TCommand command, ICommandHandler<TCommand, TResponse> handler, CancellationToken ct)
        where TCommand : ICommand<TResponse> =>
        (await handler.HandleAsync(command, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("api/cmp/v1/bureaus/status")]
    [Authorize(Policy = "cmp.Bureau.status")]
    public async Task<IResult> StatusAsync([FromQuery] Guid? policyId, [FromQuery] string? plate, [FromServices] BureauEngine engine, CancellationToken ct)
    {
        var result = await engine.StatusAsync(policyId, plate, ct).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error!, HttpContext);
    }

    [HttpPost("api/cmp/v1/bureaus/retransmit")]
    [Authorize(Policy = "cmp.Bureau.retransmit")]
    public Task<IResult> RetransmitAsync([FromBody] BureauRetransmitRequest request, [FromServices] ICommandHandler<RetransmitBureauFacts, BureauRetransmitResponse> handler, CancellationToken ct) =>
        RunHandler(new RetransmitBureauFacts(request), handler, ct);

    [HttpPost("api/cmp/v1/bureau-manual-files/generate")]
    [Authorize(Policy = "cmp.BureauManualFile.generate")]
    public Task<IResult> GenerateAsync([FromBody] BureauManualFileGenerateRequest request, [FromServices] ICommandHandler<GenerateBureauManualFile, BureauManualFileGenerateResponse> handler, CancellationToken ct) =>
        RunHandler(new GenerateBureauManualFile(request), handler, ct);

    [HttpPost("api/cmp/v1/bureau-manual-files/record-response")]
    [Authorize(Policy = "cmp.BureauManualFile.recordResponse")]
    public Task<IResult> RecordResponseAsync([FromBody] BureauManualFileRecordResponseRequest request, [FromServices] ICommandHandler<RecordBureauManualFileResponse, BureauManualFileRecordResponseResponse> handler, CancellationToken ct) =>
        RunHandler(new RecordBureauManualFileResponse(request), handler, ct);

    /// <summary>cmp.Bureau.reconcile: read only comparison of the local insured vehicles with the bureau's register.</summary>
    [HttpPost("api/cmp/v1/bureaus/reconcile")]
    [Authorize(Policy = "cmp.Bureau.reconcile")]
    public async Task<IResult> ReconcileAsync([FromBody] BureauReconcileRequest request, [FromServices] BureauEngine engine, CancellationToken ct)
    {
        var result = await engine.ReconcileAsync(request?.File, request?.Evidence, ct).ConfigureAwait(false);
        return result.IsSuccess
            ? Results.Ok(new BureauReconcileResponse { Submission = BureauJson.ToElement(result.Value.Submission), Breaks = BureauJson.ToElement(result.Value.Breaks) })
            : HttpResults.Problem(result.Error!, HttpContext);
    }

    [HttpPost("api/cmp/v1/bureaus/handover")]
    [Authorize(Policy = "cmp.Bureau.handover")]
    public Task<IResult> HandoverAsync([FromBody] BureauHandoverRequest request, [FromServices] ICommandHandler<HandOverBureauRecords, JsonElement> handler, CancellationToken ct) =>
        RunHandler(new HandOverBureauRecords(request), handler, ct);
}

internal static class BureauRegistration
{
    public static IServiceCollection AddBureau(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BureauOptions>().Bind(configuration.GetSection(BureauOptions.Section));
        services.AddScoped<BureauEngine>();
        services.AddCommandAuditor<RetransmitBureauFacts, BureauRetransmitResponse, RetransmitBureauFactsAuditor>();
        services.AddCommandAuditor<GenerateBureauManualFile, BureauManualFileGenerateResponse, GenerateBureauManualFileAuditor>();
        services.AddCommandAuditor<RecordBureauManualFileResponse, BureauManualFileRecordResponseResponse, RecordBureauManualFileResponseAuditor>();
        services.AddCommandAuditor<HandOverBureauRecords, JsonElement, HandOverBureauRecordsAuditor>();
        services.AddCommand<RetransmitBureauFacts, BureauRetransmitResponse, RetransmitBureauFactsHandler>(CommandDescriptor.For("cmp.Bureau.retransmit"));
        services.AddCommand<GenerateBureauManualFile, BureauManualFileGenerateResponse, GenerateBureauManualFileHandler>(CommandDescriptor.For("cmp.BureauManualFile.generate"));
        services.AddCommand<RecordBureauManualFileResponse, BureauManualFileRecordResponseResponse, RecordBureauManualFileResponseHandler>(CommandDescriptor.For("cmp.BureauManualFile.recordResponse"));
        services.AddCommand<HandOverBureauRecords, JsonElement, HandOverBureauRecordsHandler>(CommandDescriptor.For("cmp.Bureau.handover") with { SupportsDryRun = true });
        return services;
    }
}
