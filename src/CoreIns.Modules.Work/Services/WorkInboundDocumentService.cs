using System.Text.Json;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Modules.Work.Domain;
using CoreIns.Modules.Work.Inbound;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Work.Services;

/// <summary>
/// The in-process contract <see cref="IWorkInboundDocumentService"/> (BO-CHN-09): other modules (the partner API) submit an inbound envelope.
/// Only <c>submit</c> is built in-process; the staff operations run over HTTP.
/// </summary>
internal sealed class WorkInboundDocumentService(RequestContext context, ICommandHandler<SubmitInbound, InboundDocumentSubmitResponse> submit) : IWorkInboundDocumentService
{
    public async Task<InboundDocumentSubmitResponse> SubmitAsync(InboundDocumentSubmitRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await submit.HandleAsync(new SubmitInbound(request), cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
        }
    }

    public Task<InboundDocumentExportResponse> ExportAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentGetResponse> GetAsync(string id, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentLinkResponse> LinkAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentListPage> ListAsync(string? cursor = null, int? limit = null, string? state = null, string? objectRef = null, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentRedactResponse> RedactAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentRejectResponse> RejectAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentRelinkResponse> RelinkAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentReprocessResponse> ReprocessAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentSplitResponse> SplitAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    public Task<InboundDocumentVerifyResponse> VerifyAsync(JsonElement request, CommandOptions options, CancellationToken cancellationToken = default) => throw NotAvailable();

    private static DomainException NotAvailable() =>
        new(WorkErrors.Of(WorkErrors.NotAvailable, "Only wrk.InboundDocument.submit is served in-process (BO-CHN-09)."));
}
