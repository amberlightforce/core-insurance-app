using System.Text.Json;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Compliance.Complaints;

/// <summary>
/// The in-process contract <see cref="IComplianceComplaintService"/> (D-ARC-16): <c>create</c> and <c>link</c> run the same pipeline as the REST
/// facade (BO-WRK-09 converts a back-office request into a complaint); <c>import</c> is not available in process.
/// The caller, not this service, decides who may create a complaint (the HTTP permission policy is not applied here).
/// </summary>
internal sealed class ComplianceComplaintService(
    RequestContext context,
    ICommandHandler<CreateComplaint, ComplaintCreateResponse> create,
    ICommandHandler<LinkComplaint, ComplaintLinkResponse> link) : IComplianceComplaintService
{
    public async Task<ComplaintCreateResponse> CreateAsync(ComplaintCreateRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await create.HandleAsync(new CreateComplaint(request), cancellationToken).ConfigureAwait(false));
        }
    }

    public async Task<ComplaintLinkResponse> LinkAsync(ComplaintLinkRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await link.HandleAsync(new LinkComplaint(request), cancellationToken).ConfigureAwait(false));
        }
    }

    public Task<JsonElement> ImportAsync(ComplaintImportRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        throw new DomainException(DomainError.Of(ModuleCode.CMP, "NOT-AVAILABLE", "cmp.Complaint.import is not available in process."));

    private static T Unwrap<T>(Result<T> result) => result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
}
