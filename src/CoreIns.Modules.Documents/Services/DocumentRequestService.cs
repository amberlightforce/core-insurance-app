using CoreIns.Modules.Documents.Commands;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.SharedKernel.Results;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Documents.Services;

/// <summary>The in-process <see cref="IDocumentRequestService"/>: runs the request command in the caller's unit of work.</summary>
internal sealed class DocumentRequestService(ICommandHandler<RequestDocument, DocumentRequestOutcome> handler, ICommandHandler<IssueProofOfCover, DocumentRequestOutcome> proofOfCover, RequestContext context) : IDocumentRequestService
{
    public async Task<DocumentRequestOutcome> RequestAsync(DocumentRequestSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var result = await handler.HandleAsync(new RequestDocument(spec), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
    }

    public async Task<DocumentRequestOutcome> IssueProofOfCoverAsync(PolicyTransactionId transactionId, PartyId? onBehalfOfParty = null, CancellationToken cancellationToken = default)
    {
        // The cover note is idempotent per policy and term by itself, so a fresh key per call is enough for the command pipeline.
        var options = CommandOptions.New();
        Result<DocumentRequestOutcome> result;
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            result = await proofOfCover.HandleAsync(new IssueProofOfCover(transactionId, onBehalfOfParty), cancellationToken).ConfigureAwait(false);
        }

        return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
    }
}
