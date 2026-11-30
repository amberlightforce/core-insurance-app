using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Compliance.Evidence;

internal sealed record SubmitEvidence(EvidenceSubmitRequest Request) : ICommand<EvidenceSubmitResponse>;

internal sealed record ExportTraceability(TraceabilityExportRequest Request) : ICommand<TraceabilityExportResponse>;

internal sealed class SubmitEvidenceHandler(EvidenceEngine engine) : ICommandHandler<SubmitEvidence, EvidenceSubmitResponse>
{
    public Task<Result<EvidenceSubmitResponse>> HandleAsync(SubmitEvidence command, CancellationToken cancellationToken) => engine.SubmitAsync(command.Request, cancellationToken);
}

internal sealed class ExportTraceabilityHandler(EvidenceEngine engine) : ICommandHandler<ExportTraceability, TraceabilityExportResponse>
{
    public Task<Result<TraceabilityExportResponse>> HandleAsync(ExportTraceability command, CancellationToken cancellationToken) => engine.ExportAsync(command.Request, cancellationToken);
}

internal sealed class SubmitEvidenceAuditor : ICommandAuditor<SubmitEvidence, EvidenceSubmitResponse>
{
    public CommandAuditFacts Describe(SubmitEvidence command, Result<EvidenceSubmitResponse>? result) =>
        new()
        {
            BusinessKeys = BusinessKeys.Empty,
            Changes = AuditDiff.Compute(null, new { records = result is { IsSuccess: true } ok ? ok.Value.Records.Count : 0, created = result is { IsSuccess: true } ok2 ? ok2.Value.CreatedCount : 0 }),
        };
}

internal sealed class ExportTraceabilityAuditor : ICommandAuditor<ExportTraceability, TraceabilityExportResponse>
{
    public CommandAuditFacts Describe(ExportTraceability command, Result<TraceabilityExportResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { rows = result is { IsSuccess: true } ok ? ok.Value.File.RowCount : 0 }) };
}

/// <summary>REST facade of <c>cmp.Evidence.submit</c> and <c>cmp.Traceability.export</c> (contracts/openapi/cmp.yaml, BO-CMP-12).</summary>
[ApiController]
#pragma warning disable CA1822 // Not static: ASP.NET does not route static controller methods.
internal sealed class EvidenceController : ControllerBase
{
    [HttpPost("api/cmp/v1/evidence/submit")]
    [Authorize(Policy = "cmp.Evidence.submit")]
    public async Task<IResult> SubmitAsync([FromBody] EvidenceSubmitRequest request, [FromServices] ICommandHandler<SubmitEvidence, EvidenceSubmitResponse> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new SubmitEvidence(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/traceability/export")]
    [Authorize(Policy = "cmp.Traceability.export")]
    public async Task<IResult> ExportAsync([FromBody] TraceabilityExportRequest request, [FromServices] ICommandHandler<ExportTraceability, TraceabilityExportResponse> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new ExportTraceability(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

internal static class EvidenceRegistration
{
    public static IServiceCollection AddEvidence(this IServiceCollection services)
    {
        services.AddScoped<EvidenceEngine>();
        services.AddCommandAuditor<SubmitEvidence, EvidenceSubmitResponse, SubmitEvidenceAuditor>();
        services.AddCommandAuditor<ExportTraceability, TraceabilityExportResponse, ExportTraceabilityAuditor>();
        services.AddCommand<SubmitEvidence, EvidenceSubmitResponse, SubmitEvidenceHandler>(CommandDescriptor.For("cmp.Evidence.submit"));
        services.AddCommand<ExportTraceability, TraceabilityExportResponse, ExportTraceabilityHandler>(CommandDescriptor.For("cmp.Traceability.export"));
        return services;
    }
}
