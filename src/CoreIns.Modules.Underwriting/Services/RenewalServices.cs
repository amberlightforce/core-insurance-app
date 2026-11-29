using CoreIns.Modules.Underwriting.Commands;
using CoreIns.Modules.Underwriting.Contracts;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;

namespace CoreIns.Modules.Underwriting.Services;

/// <summary><c>uw.RenewalDirection.get</c> in-process (D-ARC-16): the POL renewal job reads the direction of a term.</summary>
internal sealed class UnderwritingRenewalDirectionService(RenewalDirectionQueries queries) : IUnderwritingRenewalDirectionService
{
    public async Task<RenewalDirectionGetResponse> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await queries.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
    }
}

/// <summary><c>uw.DisclosureFinding.get</c> and <c>record</c> in-process (D-ARC-16): CLM reads findings and records one from a claim.</summary>
internal sealed class UnderwritingDisclosureFindingService(
    DisclosureFindingQueries queries, ICommandHandler<RecordDisclosureFinding, DisclosureFindingRecordResponse> record) : IUnderwritingDisclosureFindingService
{
    public async Task<DisclosureFindingGetResponse> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await queries.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
    }

    public async Task<DisclosureFindingRecordResponse> RecordAsync(DisclosureFindingRecordRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        // TODO(hardening): honour options.IdempotencyKey and options.DryRun on the in-process path like the HTTP pipeline does.
        var result = await record.HandleAsync(new RecordDisclosureFinding(request), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
    }
}
