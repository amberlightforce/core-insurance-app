using CoreIns.Modules.Claims.Api;
using CoreIns.Modules.Claims.Commands;
using CoreIns.Modules.Claims.Commands.Vendors;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Claims.Services;

/// <summary>Shared plumbing of the in-process contracts: commands run through the pipeline with the caller's options.</summary>
internal static class InProcess
{
    public static async Task<T> RunAsync<TCommand, T>(RequestContext context, ICommandHandler<TCommand, T> handler, TCommand command, CommandOptions options, CancellationToken cancellationToken)
        where TCommand : ICommand<T>
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await handler.HandleAsync(command, cancellationToken).ConfigureAwait(false));
        }
    }

    public static T Unwrap<T>(Result<T> result) => result.IsSuccess ? result.Value : throw new DomainException(result.Error!);

    public static DomainException NotAvailable(string operation) =>
        new(DomainError.Of(ModuleCode.CLM, "NOT-AVAILABLE", $"{operation} is not built yet (SL2-CLM-CORE builds FNOL submit/validate/get, claim get/search/close and exposure create)."));
}

/// <summary>The in-process contract <see cref="IClaimsFnolService"/>: submit, validate and saveDraft (BO-CLM-02).</summary>
internal sealed class ClaimsFnolService(
    RequestContext context, ICommandHandler<SubmitFnol, FnolSubmitResponse> submit, ICommandHandler<SaveFnolDraft, FnolSaveDraftResponse> saveDraft, FnolValidation validation) : IClaimsFnolService
{
    public Task<FnolSubmitResponse> SubmitAsync(FnolSubmitRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, submit, new SubmitFnol(request), options, cancellationToken);

    public Task<FnolValidateResponse> ValidateAsync(FnolValidateRequest request, CancellationToken cancellationToken = default) =>
        validation.ValidateAsync(request, cancellationToken);

    public Task<FnolSaveDraftResponse> SaveDraftAsync(FnolSaveDraftRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, saveDraft, new SaveFnolDraft(request), options, cancellationToken);
}

/// <summary>The in-process contract <see cref="IClaimsClaimService"/>: get and search.</summary>
internal sealed class ClaimsClaimService(RequestContext context, ClaimProtection protection, ClaimReader reader) : IClaimsClaimService
{
    public async Task<ClaimGetResponse> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var view = Guid.TryParse(id, out var claimId)
            ? await reader.GetAsync(protection.Current(context), context.LegalEntity!.Value.Value, new ClaimId(claimId), cancellationToken).ConfigureAwait(false)
            : null;
        return view is null ? throw new DomainException(ClaimSupport.NotFound("claim")) : new ClaimGetResponse { Claim = view };
    }

    public async Task<ClaimSearchPage> SearchAsync(string? cursor = null, int? limit = null, string? claimNumber = null, CancellationToken cancellationToken = default) =>
        InProcess.Unwrap(await ClaimSearch.RunAsync(reader, protection.Current(context), new ClaimSearchCriteria { ClaimNumber = claimNumber }, limit, cursor, cancellationToken)
            .ConfigureAwait(false));

    public async Task<ClaimSearchPage> SearchByCriteriaAsync(ClaimSearchCriteria request, string? cursor = null, int? limit = null, CancellationToken cancellationToken = default) =>
        InProcess.Unwrap(await ClaimSearch.RunAsync(reader, protection.Current(context), request, limit, cursor, cancellationToken).ConfigureAwait(false));
}

/// <summary>
/// The in-process contract <see cref="IClaimsClaimTrackingService"/> (BO-CHN-07): the watch-list reader for channel modules. It returns the full
/// tracking view (reserves, handler, large-loss flag); the caller owns the minimisation and the ownership check (CHN portal and partner API).
/// </summary>
internal sealed class ClaimsClaimTrackingService(RequestContext context, ClaimProtection protection, ClaimTrackingReader reader) : IClaimsClaimTrackingService
{
    public async Task<ClaimTrackingGetResponse> GetAsync(string id, string? claim = null, string? party = null, string? policy = null, CancellationToken cancellationToken = default)
    {
        var view = await reader.GetAsync(protection.Current(context), id, cancellationToken).ConfigureAwait(false);
        return view is null ? throw new DomainException(ClaimSupport.NotFound("claim")) : new ClaimTrackingGetResponse { TrackingView = view };
    }

    public async Task<ClaimTrackingListPage> ListAsync(
        string? cursor = null, int? limit = null, string? claim = null, string? party = null, string? policy = null, string? status = null, string? catCode = null,
        bool? largeLoss = null, int? minAgeDays = null, CancellationToken cancellationToken = default)
    {
        var upper = status?.ToUpperInvariant() ?? ClaimStates.Open;
        if (!ClaimTrackingReader.TryPage(limit, out var take) || minAgeDays is < 0 || upper is not (ClaimStates.Open or ClaimStates.Closed or ClaimStates.Draft)
            || (party is not null && !Guid.TryParse(party, out _)) || cursor is { Length: > 128 })
        {
            throw new DomainException(DomainError.Of(ModuleCode.CLM, "VALIDATION", "limit must be 1..200, status OPEN or CLOSED, party a UUID, minAgeDays at least 0."));
        }

        try
        {
            return await reader.ListAsync(protection.Current(context), new TrackingFilter(upper, claim, party, policy, catCode, largeLoss, minAgeDays), cursor, take, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (FormatException)
        {
            throw new DomainException(DomainError.Of(ModuleCode.CLM, "VALIDATION", "The cursor is not valid."));
        }
    }
}

/// <summary>The in-process contract <see cref="IClaimsFinancialsService"/>: derived balances as of a record time (REQ-CLM-101); dailyTotals is later.</summary>
internal sealed class ClaimsFinancialsService(RequestContext context, ClaimProtection protection, FinancialsReader reader, CoreIns.Platform.Time.IClock clock) : IClaimsFinancialsService
{
    public async Task<FinancialsGetResponse> GetAsync(ValidAt? validAt = null, CoreIns.SharedKernel.Instant? knownAt = null, string? claim = null, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(claim, out var id) || !await reader.ClaimExistsAsync(protection.Current(context), new ClaimId(id), cancellationToken).ConfigureAwait(false))
        {
            throw new DomainException(ClaimSupport.NotFound("claim"));
        }

        return await reader.GetAsync(new ClaimId(id), knownAt ?? clock.Now, cancellationToken).ConfigureAwait(false);
    }

    public Task<FinancialsDailyTotalsResponse> DailyTotalsAsync(string? legalEntity = null, CoreIns.SharedKernel.BusinessDate? accountingDate = null, CancellationToken cancellationToken = default) =>
        throw InProcess.NotAvailable("clm.Financials.dailyTotals");
}

/// <summary>
/// The in-process contract <see cref="IClaimsTransactionSetService"/>: <c>approve</c> is CLM-ERR-NOT-AVAILABLE by design;
/// a referred set is decided in the PLT inbox (<c>plt.Approval.decide</c>) and CLM applies <c>ApprovalDecided</c> (one path).
/// </summary>
internal sealed class ClaimsTransactionSetService : IClaimsTransactionSetService
{
    public Task<TransactionSetApproveResponse> ApproveAsync(TransactionSetApproveRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        throw InProcess.NotAvailable("clm.TransactionSet.approve (decide through plt.Approval.decide)");
}

/// <summary>
/// The in-process contract <see cref="IClaimsServiceService"/> (BO-CHN-10): the CHN partner facade requests a vendor service and lists the services of a claim
/// (to check that a service belongs to a claim of the partner book). CHN owns the ownership check; CLM applies its own rules unchanged.
/// </summary>
internal sealed class ClaimsServiceService(
    RequestContext context, ClaimProtection protection, ClaimsDbContext db, ServiceSupport support, ICommandHandler<RequestService, ServiceRequestResponse> request) : IClaimsServiceService
{
    public Task<ServiceRequestResponse> RequestAsync(ServiceRequestRequest requestBody, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, request, new RequestService(requestBody), options, cancellationToken);

    public async Task<ServiceListPage> ListAsync(string id, CancellationToken cancellationToken = default)
    {
        var legalEntity = protection.Current(context);
        var claim = Guid.TryParse(id, out var guid)
            ? await db.Claims.AsNoTracking().Where(c => c.LegalEntityId == legalEntity && c.ClaimId == new ClaimId(guid))
                .Select(c => new { c.ClaimId, c.InsuredPartyId }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        if (claim is null)
        {
            throw new DomainException(ClaimSupport.NotFound("claim"));
        }

        var rows = await db.ServiceRequests.AsNoTracking().Where(s => s.LegalEntityId == legalEntity && s.ClaimId == claim.ClaimId)
            .OrderBy(s => s.RequestedAt).ThenBy(s => s.ServiceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ServiceListPage { Items = await support.ViewsAsync(rows, claim.InsuredPartyId, cancellationToken).ConfigureAwait(false), NextCursor = null, Limit = 200 };
    }
}

/// <summary>The in-process contract <see cref="IClaimsVendorInvoiceService"/> (BO-CHN-10): the CHN partner facade submits a vendor invoice.</summary>
internal sealed class ClaimsVendorInvoiceService(RequestContext context, ICommandHandler<SubmitVendorInvoice, VendorInvoiceSubmitResponse> submit) : IClaimsVendorInvoiceService
{
    public Task<VendorInvoiceSubmitResponse> SubmitAsync(VendorInvoiceSubmitRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, submit, new SubmitVendorInvoice(request), options, cancellationToken);
}
