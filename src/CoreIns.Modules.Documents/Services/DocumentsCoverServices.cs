using CoreIns.Modules.Documents.Commands;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Documents.Services;

/// <summary>In-process <see cref="IDocumentsProofOfCoverService"/> (generated contract): runs the issue command under the caller's options.</summary>
internal sealed class DocumentsProofOfCoverService(ICommandHandler<IssueProofOfCover, DocumentRequestOutcome> handler, RequestContext context) : IDocumentsProofOfCoverService
{
    public async Task<ProofOfCoverIssueResponse> IssueAsync(ProofOfCoverIssueRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await handler.HandleAsync(new IssueProofOfCover(request.TransactionId), cancellationToken).ConfigureAwait(false);
            return result.IsSuccess
                ? new ProofOfCoverIssueResponse { DocumentId = result.Value.DocumentId, DocumentNumber = result.Value.DocumentNumber }
                : throw new DomainException(result.Error!);
        }
    }
}

/// <summary>In-process <see cref="IDocumentsIpidService"/> (generated contract).</summary>
internal sealed class DocumentsIpidService(ICommandHandler<PublishIpid, IpidGetResponse> handler) : IDocumentsIpidService
{
    public async Task<IpidGetResponse> GetAsync(ProductVersionNumber productVersion, string product, string offering, string language, CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new PublishIpid(productVersion, product, offering, language), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
    }
}
