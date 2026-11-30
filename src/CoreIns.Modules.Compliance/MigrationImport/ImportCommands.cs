using System.Text.Json;
using System.Text.Json.Nodes;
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

namespace CoreIns.Modules.Compliance.MigrationImport;

internal sealed record ImportComplaints(ComplaintImportRequest Request) : ICommand<JsonElement>;

internal sealed record ImportDsars(DsarImportRequest Request) : ICommand<JsonElement>;

internal sealed record ImportFiscalDocuments(FiscalDocumentImportRequest Request) : ICommand<JsonElement>;

internal sealed record ImportClocks(ClockImportRequest Request) : ICommand<JsonElement>;

internal static class ImportJson
{
    public static Result<JsonElement> ToElement(Result<JsonObject> result) =>
        result.IsSuccess ? JsonSerializer.SerializeToElement(result.Value) : result.Error!;
}

internal sealed class ImportComplaintsHandler(ImportEngine engine) : ICommandHandler<ImportComplaints, JsonElement>
{
    public async Task<Result<JsonElement>> HandleAsync(ImportComplaints command, CancellationToken cancellationToken) =>
        ImportJson.ToElement(await engine.ImportComplaintsAsync(command.Request, cancellationToken).ConfigureAwait(false));
}

internal sealed class ImportDsarsHandler(ImportEngine engine) : ICommandHandler<ImportDsars, JsonElement>
{
    public async Task<Result<JsonElement>> HandleAsync(ImportDsars command, CancellationToken cancellationToken) =>
        ImportJson.ToElement(await engine.ImportDsarsAsync(command.Request, cancellationToken).ConfigureAwait(false));
}

internal sealed class ImportFiscalDocumentsHandler(ImportEngine engine) : ICommandHandler<ImportFiscalDocuments, JsonElement>
{
    public async Task<Result<JsonElement>> HandleAsync(ImportFiscalDocuments command, CancellationToken cancellationToken) =>
        ImportJson.ToElement(await engine.ImportFiscalDocumentsAsync(command.Request, cancellationToken).ConfigureAwait(false));
}

internal sealed class ImportClocksHandler(ImportEngine engine) : ICommandHandler<ImportClocks, JsonElement>
{
    public async Task<Result<JsonElement>> HandleAsync(ImportClocks command, CancellationToken cancellationToken) =>
        ImportJson.ToElement(await engine.ImportClocksAsync(command.Request, cancellationToken).ConfigureAwait(false));
}

internal sealed class ImportAuditor<TCommand> : ICommandAuditor<TCommand, JsonElement>
    where TCommand : ICommand<JsonElement>
{
    public CommandAuditFacts Describe(TCommand command, Result<JsonElement>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { import = typeof(TCommand).Name, ok = result?.IsSuccess }) };
}

/// <summary>
/// REST wrappers of the CMP imports (BO-CMP-12): <c>cmp.Complaint.import</c>, <c>cmp.Dsar.import</c>, <c>cmp.Clock.import</c>,
/// <c>cmp.FiscalDocument.import</c> (<c>cmp.Bureau.handover</c> lives in the bureau controller). Migration service actor only.
/// </summary>
[ApiController]
#pragma warning disable CA1822 // Not static: ASP.NET does not route static controller methods.
internal sealed class ImportController : ControllerBase
{
    private async Task<IResult> RunHandler<TCommand>(TCommand command, ICommandHandler<TCommand, JsonElement> handler, CancellationToken ct)
        where TCommand : ICommand<JsonElement> =>
        (await handler.HandleAsync(command, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/complaints/import")]
    [Authorize(Policy = "cmp.Complaint.import")]
    public Task<IResult> ComplaintsAsync([FromBody] ComplaintImportRequest request, [FromServices] ICommandHandler<ImportComplaints, JsonElement> handler, CancellationToken ct) =>
        RunHandler(new ImportComplaints(request), handler, ct);

    [HttpPost("api/cmp/v1/dsar/import")]
    [Authorize(Policy = "cmp.Dsar.import")]
    public Task<IResult> DsarsAsync([FromBody] DsarImportRequest request, [FromServices] ICommandHandler<ImportDsars, JsonElement> handler, CancellationToken ct) =>
        RunHandler(new ImportDsars(request), handler, ct);

    [HttpPost("api/cmp/v1/clocks/import")]
    [Authorize(Policy = "cmp.Clock.import")]
    public Task<IResult> ClocksAsync([FromBody] ClockImportRequest request, [FromServices] ICommandHandler<ImportClocks, JsonElement> handler, CancellationToken ct) =>
        RunHandler(new ImportClocks(request), handler, ct);

    [HttpPost("api/cmp/v1/fiscal-documents/import")]
    [Authorize(Policy = "cmp.FiscalDocument.import")]
    public Task<IResult> FiscalDocumentsAsync([FromBody] FiscalDocumentImportRequest request, [FromServices] ICommandHandler<ImportFiscalDocuments, JsonElement> handler, CancellationToken ct) =>
        RunHandler(new ImportFiscalDocuments(request), handler, ct);
}

internal static class ImportRegistration
{
    public static IServiceCollection AddImports(this IServiceCollection services)
    {
        services.AddScoped<ImportEngine>();
        services.AddCommandAuditor<ImportComplaints, JsonElement, ImportAuditor<ImportComplaints>>();
        services.AddCommandAuditor<ImportDsars, JsonElement, ImportAuditor<ImportDsars>>();
        services.AddCommandAuditor<ImportClocks, JsonElement, ImportAuditor<ImportClocks>>();
        services.AddCommandAuditor<ImportFiscalDocuments, JsonElement, ImportAuditor<ImportFiscalDocuments>>();
        services.AddCommand<ImportComplaints, JsonElement, ImportComplaintsHandler>(CommandDescriptor.For("cmp.Complaint.import") with { SupportsDryRun = true });
        services.AddCommand<ImportDsars, JsonElement, ImportDsarsHandler>(CommandDescriptor.For("cmp.Dsar.import") with { SupportsDryRun = true });
        services.AddCommand<ImportClocks, JsonElement, ImportClocksHandler>(CommandDescriptor.For("cmp.Clock.import") with { SupportsDryRun = true });
        services.AddCommand<ImportFiscalDocuments, JsonElement, ImportFiscalDocumentsHandler>(CommandDescriptor.For("cmp.FiscalDocument.import") with { SupportsDryRun = true });
        return services;
    }
}
