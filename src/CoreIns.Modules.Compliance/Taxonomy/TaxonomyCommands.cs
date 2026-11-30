using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Compliance.Taxonomy;

internal sealed record ImportTaxonomy(TaxonomyImportRequest Request) : ICommand<TaxonomyImportResponse>;

internal sealed record ActivateTaxonomy(TaxonomyActivateRequest Request) : ICommand<TaxonomyActivateResponse>;

internal sealed record RenderXbrl(SubmissionRenderXbrlRequest Request) : ICommand<SubmissionRenderXbrlResponse>;

internal sealed record ValidateTaxonomy(SubmissionValidateTaxonomyRequest Request) : ICommand<SubmissionValidateTaxonomyResponse>;

internal sealed class ImportTaxonomyHandler(TaxonomyEngine engine) : ICommandHandler<ImportTaxonomy, TaxonomyImportResponse>
{
    public async Task<Result<TaxonomyImportResponse>> HandleAsync(ImportTaxonomy command, CancellationToken cancellationToken) =>
        (await engine.ImportAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new TaxonomyImportResponse { TaxonomyVersion = v });
}

internal sealed class ActivateTaxonomyHandler(TaxonomyEngine engine) : ICommandHandler<ActivateTaxonomy, TaxonomyActivateResponse>
{
    public async Task<Result<TaxonomyActivateResponse>> HandleAsync(ActivateTaxonomy command, CancellationToken cancellationToken) =>
        (await engine.ActivateAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new TaxonomyActivateResponse { TaxonomyVersion = v });
}

internal sealed class RenderXbrlHandler(TaxonomyEngine engine) : ICommandHandler<RenderXbrl, SubmissionRenderXbrlResponse>
{
    public Task<Result<SubmissionRenderXbrlResponse>> HandleAsync(RenderXbrl command, CancellationToken cancellationToken) => engine.RenderAsync(command.Request, cancellationToken);
}

internal sealed class ValidateTaxonomyHandler(TaxonomyEngine engine) : ICommandHandler<ValidateTaxonomy, SubmissionValidateTaxonomyResponse>
{
    public Task<Result<SubmissionValidateTaxonomyResponse>> HandleAsync(ValidateTaxonomy command, CancellationToken cancellationToken) => engine.ValidateAsync(command.Request, cancellationToken);
}

internal sealed class ImportTaxonomyAuditor : ICommandAuditor<ImportTaxonomy, TaxonomyImportResponse>
{
    public CommandAuditFacts Describe(ImportTaxonomy command, Result<TaxonomyImportResponse>? result) =>
        new()
        {
            BusinessKeys = BusinessKeys.Empty,
            Changes = AuditDiff.Compute(null, new { version = command.Request.Version, taxonomyId = result is { IsSuccess: true } ok ? ok.Value.TaxonomyVersion.TaxonomyId : (Guid?)null }),
        };
}

internal sealed class ActivateTaxonomyAuditor : ICommandAuditor<ActivateTaxonomy, TaxonomyActivateResponse>
{
    public CommandAuditFacts Describe(ActivateTaxonomy command, Result<TaxonomyActivateResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { packageCode = command.Request.PackageCode, version = command.Request.Version, status = result is { IsSuccess: true } ok ? ok.Value.TaxonomyVersion.Status : null }) };
}

internal sealed class RenderXbrlAuditor : ICommandAuditor<RenderXbrl, SubmissionRenderXbrlResponse>
{
    public CommandAuditFacts Describe(RenderXbrl command, Result<SubmissionRenderXbrlResponse>? result) =>
        new()
        {
            BusinessKeys = BusinessKeys.Empty.With("submissionId", command.Request.SubmissionId.ToString("D")),
            Changes = AuditDiff.Compute(null, new { submissionId = command.Request.SubmissionId, instanceHash = result is { IsSuccess: true } ok ? ok.Value.InstanceHash?.Value : null }),
        };
}

internal sealed class ValidateTaxonomyAuditor : ICommandAuditor<ValidateTaxonomy, SubmissionValidateTaxonomyResponse>
{
    public CommandAuditFacts Describe(ValidateTaxonomy command, Result<SubmissionValidateTaxonomyResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("submissionId", command.Request.SubmissionId.ToString("D")), Changes = AuditDiff.Compute(null, new { submissionId = command.Request.SubmissionId }) };
}

/// <summary>The in-process contract <see cref="IComplianceTaxonomyService"/> (cmp.Taxonomy.import).</summary>
internal sealed class ComplianceTaxonomyService(TaxonomyEngine engine, RequestContext context) : IComplianceTaxonomyService
{
    public async Task<TaxonomyImportResponse> ImportAsync(TaxonomyImportRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await engine.ImportAsync(request, cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? new TaxonomyImportResponse { TaxonomyVersion = result.Value } : throw new DomainException(result.Error!);
        }
    }
}

/// <summary>REST facade of cmp.Taxonomy.* and the XBRL operations of cmp.Submission.* (contracts/openapi/cmp.yaml, BO-CMP-11).</summary>
[ApiController]
#pragma warning disable CA1822 // Not static: ASP.NET does not route static controller methods.
internal sealed class TaxonomyController : ControllerBase
{
    private async Task<IResult> RunHandler<TCommand, TResponse>(TCommand command, ICommandHandler<TCommand, TResponse> handler, CancellationToken ct)
        where TCommand : ICommand<TResponse> =>
        (await handler.HandleAsync(command, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/taxonomies/import")]
    [Authorize(Policy = "cmp.Taxonomy.import")]
    public Task<IResult> ImportAsync([FromBody] TaxonomyImportRequest request, [FromServices] ICommandHandler<ImportTaxonomy, TaxonomyImportResponse> handler, CancellationToken ct) =>
        RunHandler(new ImportTaxonomy(request), handler, ct);

    [HttpPost("api/cmp/v1/taxonomies/activate")]
    [Authorize(Policy = "cmp.Taxonomy.activate")]
    public Task<IResult> ActivateAsync([FromBody] TaxonomyActivateRequest request, [FromServices] ICommandHandler<ActivateTaxonomy, TaxonomyActivateResponse> handler, CancellationToken ct) =>
        RunHandler(new ActivateTaxonomy(request), handler, ct);

    [HttpGet("api/cmp/v1/taxonomies")]
    [Authorize(Policy = "cmp.Taxonomy.list")]
    public async Task<IResult> ListAsync([FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] TaxonomyEngine engine, CancellationToken ct) =>
        Results.Ok(await engine.ListAsync(cursor, limit, ct).ConfigureAwait(false));

    [HttpPost("api/cmp/v1/submissions/render-xbrl")]
    [Authorize(Policy = "cmp.Submission.renderXbrl")]
    public Task<IResult> RenderAsync([FromBody] SubmissionRenderXbrlRequest request, [FromServices] ICommandHandler<RenderXbrl, SubmissionRenderXbrlResponse> handler, CancellationToken ct) =>
        RunHandler(new RenderXbrl(request), handler, ct);

    [HttpPost("api/cmp/v1/submissions/validate-taxonomy")]
    [Authorize(Policy = "cmp.Submission.validateTaxonomy")]
    public Task<IResult> ValidateAsync([FromBody] SubmissionValidateTaxonomyRequest request, [FromServices] ICommandHandler<ValidateTaxonomy, SubmissionValidateTaxonomyResponse> handler, CancellationToken ct) =>
        RunHandler(new ValidateTaxonomy(request), handler, ct);
}

internal static class TaxonomyRegistration
{
    public static IServiceCollection AddTaxonomy(this IServiceCollection services)
    {
        services.AddScoped<TaxonomyEngine>();
        services.AddScoped<IComplianceTaxonomyService, ComplianceTaxonomyService>();
        services.AddCommandAuditor<ImportTaxonomy, TaxonomyImportResponse, ImportTaxonomyAuditor>();
        services.AddCommandAuditor<ActivateTaxonomy, TaxonomyActivateResponse, ActivateTaxonomyAuditor>();
        services.AddCommandAuditor<RenderXbrl, SubmissionRenderXbrlResponse, RenderXbrlAuditor>();
        services.AddCommandAuditor<ValidateTaxonomy, SubmissionValidateTaxonomyResponse, ValidateTaxonomyAuditor>();
        services.AddCommand<ImportTaxonomy, TaxonomyImportResponse, ImportTaxonomyHandler>(CommandDescriptor.For("cmp.Taxonomy.import") with { SupportsDryRun = true });
        services.AddCommand<ActivateTaxonomy, TaxonomyActivateResponse, ActivateTaxonomyHandler>(CommandDescriptor.For("cmp.Taxonomy.activate"));
        services.AddCommand<RenderXbrl, SubmissionRenderXbrlResponse, RenderXbrlHandler>(CommandDescriptor.For("cmp.Submission.renderXbrl") with { SupportsDryRun = true });
        services.AddCommand<ValidateTaxonomy, SubmissionValidateTaxonomyResponse, ValidateTaxonomyHandler>(CommandDescriptor.For("cmp.Submission.validateTaxonomy") with { SupportsDryRun = true });
        return services;
    }
}
