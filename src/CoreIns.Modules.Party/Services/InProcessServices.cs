using CoreIns.Modules.Party.Persistence;
using Microsoft.EntityFrameworkCore;
using CoreIns.Modules.Party.Commands;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Party.Domain;
using CoreIns.Modules.Party.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Party.Services;

/// <summary>
/// The in-process contract <see cref="IPartyPartyService"/> (D-ARC-16) other modules call. Commands run through the same
/// pipeline as HTTP with the caller's <see cref="CommandOptions"/> (idempotency, dry-run); a failure is thrown as a
/// <see cref="DomainException"/> carrying the PTY-ERR code. Merge, unmerge and update arrive with their work packages
/// (W6-PTY merge, W2-PTY-01 update) and fail with PTY-ERR-NOT-AVAILABLE until then.
/// </summary>
internal sealed class PartyPartyService(
    RequestContext context,
    IClock clock,
    ICommandHandler<CreateParty, PartyCreateResponse> create,
    ICommandHandler<RevealParty, PartyGetResponse> reveal,
    PartyReader reader,
    PartySearch search,
    PartyProtection protection,
    ICommandHandler<RequestPartyMerge, PartyMergeResponse> merge,
    ICommandHandler<UnmergeParty, PartyUnmergeResponse> unmerge,
    PartyMergeQueries mergeQueries) : IPartyPartyService
{
    public async Task<PartyCreateResponse> CreateAsync(PartyCreateRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await create.HandleAsync(new CreateParty(request), cancellationToken).ConfigureAwait(false));
        }
    }

    public async Task<PartyGetResponse> GetAsync(
        string id, ValidAt? validAt = null, Instant? knownAt = null, string? partyNumber = null, string? profile = null, string? revealPurpose = null,
        CancellationToken cancellationToken = default)
    {
        var now = clock.Now;
        var valid = validAt is { Date: { } date } ? date
            : validAt is { Instant: { } instant } ? new BusinessDate(DateOnly.FromDateTime(instant.ToUtcDateTime()))
            : new BusinessDate(DateOnly.FromDateTime(now.ToUtcDateTime()));
        var at = new TimePoint(valid, knownAt ?? now);
        Guid? partyId = Guid.TryParse(id, out var guid) ? guid : null;
        var number = partyId is null ? partyNumber ?? id : partyNumber;
        if (revealPurpose is not null)
        {
            var reason = context.Reason;
            context.Reason = revealPurpose;
            try
            {
                return Unwrap(await reveal.HandleAsync(new RevealParty(partyId, number, at, revealPurpose), cancellationToken).ConfigureAwait(false));
            }
            finally
            {
                context.Reason = reason;
            }
        }

        var view = await reader.GetAsync(protection.Current(context), context.LegalEntity!.Value, partyId, number, at, revealP2: false, cancellationToken)
            .ConfigureAwait(false);
        return view is null ? throw new DomainException(DomainError.Of(ModuleCode.PTY, "NOT-FOUND", "The party does not exist.")) : new PartyGetResponse { Party = view };
    }

    public Task<PartySearchPage> SearchAsync(
        ValidAt? validAt = null, string? cursor = null, int? limit = null, string? partyNumber = null, CancellationToken cancellationToken = default) =>
        RunSearchAsync(null, null, null, null, partyNumber, cursor, limit, cancellationToken);

    public Task<PartySearchPage> SearchByCriteriaAsync(
        PartySearchCriteria request, ValidAt? validAt = null, string? cursor = null, int? limit = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunSearchAsync(request.Criteria, request.Name, request.IdentifierScheme, request.IdentifierValue, request.PartyNumber, cursor, limit, cancellationToken);
    }

    private async Task<PartySearchPage> RunSearchAsync(
        string? criteria, string? name, string? scheme, string? value, string? partyNumber, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var offset = PartySearch.DecodeCursor(cursor) ?? throw new DomainException(DomainError.Of(ModuleCode.PTY, "VALIDATION", "The cursor is malformed."));
        return Unwrap(await search.SearchAsync(
            new SearchCriteria(criteria, name, scheme, value, partyNumber, Math.Clamp(limit ?? 25, 1, 200), offset), cancellationToken)
            .ConfigureAwait(false));
    }

    public async Task<PartyMergeResponse> MergeAsync(PartyMergeRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await merge.HandleAsync(new RequestPartyMerge(request), cancellationToken).ConfigureAwait(false));
        }
    }

    public async Task<PartyUnmergeResponse> UnmergeAsync(PartyUnmergeRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await unmerge.HandleAsync(new UnmergeParty(request), cancellationToken).ConfigureAwait(false));
        }
    }

    public async Task<PartySurvivorResponse> ResolveSurvivorAsync(Guid id, CancellationToken cancellationToken = default) =>
        await mergeQueries.ResolveSurvivorAsync(protection.Current(context), id, cancellationToken).ConfigureAwait(false)
        ?? throw new DomainException(DomainError.Of(ModuleCode.PTY, "NOT-FOUND", "The party does not exist."));

    public Task<PartyUpdateResponse> UpdateAsync(string id, PartyUpdateRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        throw NotAvailable("pty.Party.update"); // TODO(hardening): in-process Update (REST route is built, BO-PTY-01)

    internal static DomainException NotAvailable(string operation) =>
        new(DomainError.Of(ModuleCode.PTY, "NOT-AVAILABLE", $"{operation} is not built yet (SL-0 implements create, get and search)."));

    private static T Unwrap<T>(Result<T> result) => result.IsSuccess ? result.Value : throw new DomainException(result.Error);
}

/// <summary>The in-process contract <see cref="IPartyProducerCodeService"/>: <c>pty.ProducerCode.validate</c> for POL's bind gate.</summary>
internal sealed class PartyProducerCodeService(IntermediaryQueries queries, IClock clock) : IPartyProducerCodeService
{
    public Task<ProducerCodeValidateResponse> ValidateAsync(ProducerCodeValidateRequest request, ValidAt? validAt = null, CancellationToken cancellationToken = default)
    {
        var date = validAt is { Date: { } d } ? d
            : validAt is { Instant: { } i } ? new BusinessDate(DateOnly.FromDateTime(i.ToUtcDateTime()))
            : new BusinessDate(DateOnly.FromDateTime(clock.Now.ToUtcDateTime()));
        return queries.ValidateAsync(request, date, cancellationToken);
    }
}

/// <summary>
/// The in-process contract <see cref="IPartyProducerOfRecordService"/> (BO-PTY-09): the producer of record of a policy (id = policy id) and the bulk
/// transfer, for POL, BIL and CHN. Today is used when no date is given.
/// </summary>
internal sealed class PartyProducerOfRecordService(
    ProducerOfRecordWriter writer, ICommandHandler<BulkTransferProducerOfRecord, ProducerOfRecordBulkTransferResponse> bulk, PartyProtection protection,
    RequestContext context, IClock clock) : IPartyProducerOfRecordService
{
    public async Task<ProducerOfRecordBulkTransferResponse> BulkTransferAsync(ProducerOfRecordBulkTransferRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        var result = await bulk.HandleAsync(new BulkTransferProducerOfRecord(request), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
    }

    public Task<ProducerOfRecordGetResponse> GetAsync(string id, BusinessDate? date = null, CancellationToken cancellationToken = default) =>
        Guid.TryParse(id, out var guid)
            ? writer.GetAsync(protection.Current(context), new PolicyId(guid), date ?? RoleSupport.Today(clock), cancellationToken)
            : throw new DomainException(DomainError.Of(ModuleCode.PTY, "VALIDATION", "The policy id is not a valid identifier."));
}

/// <summary>
/// The in-process contract <see cref="IPartyVulnerabilityService"/>: <c>pty.Vulnerability.query</c> for the non-payment cancellation gate of POL
/// (NX-HD-02). A page with no item means the party is unknown to the caller's legal entity; callers must treat that as vulnerable.
/// </summary>
internal sealed class PartyVulnerabilityService(VulnerabilityQueries queries, PartyProtection protection, RequestContext context) : IPartyVulnerabilityService
{
    public async Task<VulnerabilityQueryPage> QueryAsync(PartyId partyId, string? cursor = null, int? limit = null, CancellationToken cancellationToken = default)
    {
        var item = await queries.GetAsync(protection.Current(context), partyId, cancellationToken).ConfigureAwait(false);
        return new VulnerabilityQueryPage { Items = item is null ? [] : [item], NextCursor = null, Limit = limit };
    }
}

/// <summary>
/// The in-process contract <see cref="IPartyLocationService"/> (BO-PTY-02): change a party's addresses and contact points without HTTP, for the portal
/// customer's own contact update (BO-CHN-03, permission <c>contact.update</c> checked by the caller). Commands run through the same pipeline as HTTP
/// with the caller's <see cref="CommandOptions"/>; a failure is thrown as a <see cref="DomainException"/> carrying the PTY-ERR code.
/// </summary>
internal sealed class PartyLocationService(
    RequestContext context,
    ICommandHandler<AddLocation, LocationAddResponse> add,
    ICommandHandler<UpdateLocation, LocationUpdateResponse> update,
    ICommandHandler<RemoveLocation, LocationRemoveResponse> remove) : IPartyLocationService
{
    public async Task<LocationAddResponse> AddAsync(LocationAddRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await add.HandleAsync(new AddLocation(request), cancellationToken).ConfigureAwait(false));
        }
    }

    public async Task<LocationUpdateResponse> UpdateAsync(string id, LocationUpdateRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await update.HandleAsync(new UpdateLocation(id, request), cancellationToken).ConfigureAwait(false));
        }
    }

    public async Task<LocationRemoveResponse> RemoveAsync(LocationRemoveRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            return Unwrap(await remove.HandleAsync(new RemoveLocation(request), cancellationToken).ConfigureAwait(false));
        }
    }

    private static T Unwrap<T>(Result<T> result) => result.IsSuccess ? result.Value : throw new DomainException(result.Error);
}

/// <summary>The in-process contract <see cref="IPartyCommissionAgreementService"/> (BO-PTY-11): which commission rate applies, for BIL and CHN.</summary>
internal sealed class PartyCommissionAgreementService(CommissionResolution resolution) : IPartyCommissionAgreementService
{
    public async Task<CommissionAgreementResolveResponse> ResolveAsync(CommissionAgreementResolveRequest request, CancellationToken cancellationToken = default)
    {
        var result = await resolution.ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
    }
}

/// <summary>
/// The in-process contract <see cref="IPartyPartyRoleService"/> (BO-CLM-09: CLM checks a vendor holds the VENDOR role). <c>query</c> mirrors
/// <c>pty.PartyRole.query</c> (roles of one party, as known and valid now unless given); <c>assign</c> runs the command through the pipeline.
/// </summary>
internal sealed class PartyPartyRoleService(
    PartyDbContext db, PartyProtection protection, RequestContext context, IClock clock, ICommandHandler<AssignPartyRole, PartyRoleAssignResponse> assign) : IPartyPartyRoleService
{
    public async Task<PartyRoleAssignResponse> AssignAsync(PartyRoleAssignRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await assign.HandleAsync(new AssignPartyRole(request), cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
        }
    }

    public async Task<PartyRoleQueryPage> QueryAsync(
        PartyId partyId, string? cursor = null, int? limit = null, ValidAt? validAt = null, Instant? knownAt = null, string? roleType = null,
        CancellationToken cancellationToken = default)
    {
        var legalEntity = protection.Current(context);
        var now = clock.Now;
        var known = knownAt ?? now;
        var valid = validAt switch
        {
            { Date: { } date } => date,
            { Instant: { } instant } => new BusinessDate(DateOnly.FromDateTime(instant.ToUtcDateTime())),
            _ => new BusinessDate(DateOnly.FromDateTime(now.ToUtcDateTime())),
        };
        var rows = await db.Roles.AsNoTracking()
            .Where(r => r.LegalEntityId == legalEntity && r.PartyId == partyId && (roleType == null || r.RoleType == roleType)
                && r.RecordedFrom <= known && (r.RecordedTo == null || r.RecordedTo > known))
            .OrderBy(r => r.ValidFrom).ThenBy(r => r.RoleId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var take = Math.Clamp(limit ?? 25, 1, 200);
        return new PartyRoleQueryPage
        {
            Items = [.. rows.Where(r => new DateRange(r.ValidFrom, r.ValidTo).Contains(valid)).Take(take).Select(RoleSupport.ToView)],
            NextCursor = null,
            Limit = take,
        };
    }
}

/// <summary>
/// The in-process contract <see cref="IPartyConsentService"/> (BO-CLM-12: CLM reads a recipient's consent before it sends a claim message, and fails
/// closed when this service is missing). <c>query</c> mirrors <c>pty.Consent.query</c>; <c>record</c> and <c>withdraw</c> run the commands through the pipeline.
/// </summary>
internal sealed class PartyConsentService(
    PartyDbContext db, PartyProtection protection, RequestContext context,
    ICommandHandler<RecordConsent, ConsentRecordResponse> record, ICommandHandler<WithdrawConsent, ConsentWithdrawResponse> withdraw) : IPartyConsentService
{
    public async Task<ConsentQueryPage> QueryAsync(
        PartyId partyId, string? cursor = null, int? limit = null, string? purpose = null, string? channel = null, bool? includeHistory = null,
        CancellationToken cancellationToken = default)
    {
        var legalEntity = protection.Current(context);
        var take = Math.Clamp(limit ?? 25, 1, 200);
        var rows = await db.Consents.AsNoTracking()
            .Where(r => r.LegalEntityId == legalEntity && r.PartyId == partyId && (purpose == null || r.Purpose == purpose) && (channel == null || r.Channel == channel))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<ConsentRow> selected = includeHistory == true
            ? rows.OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.ConsentId)
            : ConsentSupport.Current(rows);
        return new ConsentQueryPage { Items = [.. selected.Take(take).Select(ConsentSupport.ToView)], NextCursor = null, Limit = take };
    }

    public async Task<ConsentRecordResponse> RecordAsync(ConsentRecordRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await record.HandleAsync(new RecordConsent(request), cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
        }
    }

    public async Task<ConsentWithdrawResponse> WithdrawAsync(ConsentWithdrawRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await withdraw.HandleAsync(new WithdrawConsent(request), cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
        }
    }
}
