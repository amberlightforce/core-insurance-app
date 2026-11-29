using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Party.Contracts.Events;
using CoreIns.Modules.Party.Domain;
using CoreIns.Modules.Party.Persistence;
using CoreIns.Modules.Party.Services;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Party.Commands;

/// <summary><c>pty.LifeEvent.start</c> (BO-PTY-13).</summary>
internal sealed record StartLifeEvent(LifeEventStartRequest Request) : ICommand<LifeEventStartResponse>;

/// <summary><c>pty.LifeEvent.complete</c>.</summary>
internal sealed record CompleteLifeEvent(LifeEventCompleteRequest Request) : ICommand<LifeEventCompleteResponse>;

/// <summary><c>pty.LifeEvent.reverse</c>.</summary>
internal sealed record ReverseLifeEvent(LifeEventReverseRequest Request) : ICommand<LifeEventReverseResponse>;

internal sealed class StartLifeEventValidator : AbstractValidator<StartLifeEvent>
{
    public StartLifeEventValidator()
    {
        RuleFor(c => c.Request.PartyId.Value).NotEmpty();
        RuleFor(c => c.Request.MemberRole).MaximumLength(64);
        RuleFor(c => c.Request.EvidenceRef).MaximumLength(200);
        RuleFor(c => c.Request.Note).MaximumLength(500);
    }
}

internal sealed class CompleteLifeEventValidator : AbstractValidator<CompleteLifeEvent>
{
    public CompleteLifeEventValidator() => RuleFor(c => c.Request.LifeEventId).NotEmpty();
}

internal sealed class ReverseLifeEventValidator : AbstractValidator<ReverseLifeEvent>
{
    public ReverseLifeEventValidator()
    {
        RuleFor(c => c.Request.LifeEventId).NotEmpty();
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(500);
    }
}

/// <summary>Codes, view mapping and effects of life events.</summary>
internal static class LifeEventSupport
{
    public const string Started = "STARTED";
    public const string Completed = "COMPLETED";
    public const string Reversed = "REVERSED";
    public const string MemberAdded = "MEMBER_ADDED";
    public const string MemberRemoved = "MEMBER_REMOVED";

    public static string Code(LifeEventStartRequest.TypeValue type) => type switch
    {
        LifeEventStartRequest.TypeValue.Marriage => "MARRIAGE",
        LifeEventStartRequest.TypeValue.Divorce => "DIVORCE",
        LifeEventStartRequest.TypeValue.Birth => "BIRTH",
        LifeEventStartRequest.TypeValue.Death => "DEATH",
        LifeEventStartRequest.TypeValue.Relocation => "RELOCATION",
        LifeEventStartRequest.TypeValue.NameChange => "NAME_CHANGE",
        _ => "OTHER",
    };

    public static bool NeedsEvidence(string type) => type is "MARRIAGE" or "DIVORCE" or "DEATH";

    public static DomainError NotFound() => DomainError.Of(ModuleCode.PTY, "NOT-FOUND", "The life event does not exist.");

    public static DomainError WrongState(string status) => DomainError.Of(ModuleCode.PTY, "STATE", $"The life event is {status} and cannot be changed this way.");

    public static async Task<LifeEventView> ViewAsync(PartyDbContext db, LifeEventRow e, CancellationToken cancellationToken)
    {
        var effects = await db.LifeEventEffects.AsNoTracking().Where(x => x.LifeEventId == e.LifeEventId).OrderBy(x => x.EffectId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new LifeEventView
        {
            LifeEventId = e.LifeEventId,
            Type = Enum.Parse<LifeEventView.TypeValue>(e.EventType.Replace("_", string.Empty, StringComparison.Ordinal), ignoreCase: true),
            PartyId = e.PartyId,
            Status = Enum.Parse<LifeEventView.StatusValue>(e.Status, ignoreCase: true),
            EffectiveDate = e.EffectiveDate,
            AccountId = e.AccountId,
            MemberRole = e.MemberRole,
            EvidenceRef = e.EvidenceRef,
            Effects = [.. effects.Select(x => new LifeEventEffect
            {
                Kind = x.Kind == MemberAdded ? LifeEventEffect.KindValue.MemberAdded : LifeEventEffect.KindValue.MemberRemoved,
                AccountId = x.AccountId,
                PartyId = x.PartyId,
            })],
        };
    }

    public static void Publish(IEventPublisher events, LifeEventRow e, bool reversed) =>
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(LifeEventRecordedV1.Descriptor), "Party", e.PartyId.Value.ToString(),
            new LifeEventRecordedV1 { PartyId = e.PartyId, LifeEventType = e.EventType, EffectiveDate = e.EffectiveDate, Reversed = reversed },
            BusinessKeys.Empty.With("partyId", e.PartyId.Value.ToString())));
}

/// <summary>
/// Records a life event (STARTED) and raises the follow-up task in WRK. MARRIAGE, DIVORCE and DEATH need an evidence reference. Nothing else
/// changes until <c>complete</c>.
/// </summary>
internal sealed class StartLifeEventHandler(
    PartyDbContext db, RequestContext context, IClock clock, PartyProtection protection, PartyWorkTasks tasks)
    : ICommandHandler<StartLifeEvent, LifeEventStartResponse>
{
    public async Task<Result<LifeEventStartResponse>> HandleAsync(StartLifeEvent command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var legalEntity = protection.Current(context);
        var type = LifeEventSupport.Code(request.Type);
        if (LifeEventSupport.NeedsEvidence(type) && string.IsNullOrWhiteSpace(request.EvidenceRef))
        {
            return DomainError.Of(ModuleCode.PTY, "EVIDENCE-REQUIRED", $"A {type} needs an evidence reference.");
        }

        if (request.MemberRole is not null && !AccountCatalogue.MemberRoles.Contains(request.MemberRole))
        {
            return RoleSupport.Invalid("memberRole", "MEMBER_ROLE", $"Unknown member role {request.MemberRole}.");
        }

        if (await RoleSupport.GuardPartyAsync(db, legalEntity, request.PartyId, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (request.AccountId is { } accountId)
        {
            var account = await AccountSupport.LoadAsync(db, legalEntity, accountId, cancellationToken).ConfigureAwait(false);
            if (account is null)
            {
                return AccountSupport.NotFound();
            }

            if (account.Status == AccountCatalogue.Withdrawn)
            {
                return AccountSupport.Withdrawn();
            }
        }

        var now = clock.Now;
        var row = new LifeEventRow
        {
            LifeEventId = Guid.CreateVersion7(), LegalEntityId = legalEntity, PartyId = request.PartyId, EventType = type, Status = LifeEventSupport.Started,
            EffectiveDate = request.EffectiveDate, AccountId = request.AccountId,
            MemberRole = request.MemberRole ?? (type == "MARRIAGE" ? "SPOUSE" : type == "BIRTH" ? "CHILD" : null),
            EvidenceRef = request.EvidenceRef, Note = request.Note, CreatedAt = now, CreatedBy = context.Actor.ToString(), UpdatedAt = now,
        };
        db.LifeEvents.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var activities = new List<string>();
        if (!context.DryRun)
        {
            var number = await tasks.RaiseAsync(
                PartyWorkTasks.LifeEventPattern, new ObjectRef(ModuleCode.PTY, "LifeEvent", row.LifeEventId.ToString("D")), $"{type}:{row.LifeEventId:D}", cancellationToken)
                .ConfigureAwait(false);
            if (number is not null)
            {
                activities.Add(number);
            }
        }

        return new LifeEventStartResponse { LifeEvent = await LifeEventSupport.ViewAsync(db, row, cancellationToken).ConfigureAwait(false), CreatedActivities = activities };
    }
}

/// <summary>
/// Applies the effects of a STARTED event: MARRIAGE and BIRTH put the party into the chosen account as a member; DIVORCE and DEATH take it out of
/// the chosen account (or of every household account when none is chosen). Each change is stored as an effect so that reverse restores exactly it.
/// TODO(hardening): DEATH of an account holder (succession), name change and relocation effects on the party record.
/// </summary>
internal sealed class CompleteLifeEventHandler(
    PartyDbContext db, RequestContext context, IClock clock, IEventPublisher events, PartyProtection protection, IOptions<PartyOptions> options)
    : ICommandHandler<CompleteLifeEvent, LifeEventCompleteResponse>
{
    public async Task<Result<LifeEventCompleteResponse>> HandleAsync(CompleteLifeEvent command, CancellationToken cancellationToken)
    {
        var legalEntity = protection.Current(context);
        var id = command.Request.LifeEventId;
        var row = await db.LifeEvents.SingleOrDefaultAsync(e => e.LegalEntityId == legalEntity && e.LifeEventId == id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return LifeEventSupport.NotFound();
        }

        if (row.Status != LifeEventSupport.Started)
        {
            return LifeEventSupport.WrongState(row.Status);
        }

        var now = clock.Now;
        if (row.EventType is "MARRIAGE" or "BIRTH" && row.AccountId is { } joinId)
        {
            var account = await AccountSupport.LoadAsync(db, legalEntity, joinId, cancellationToken).ConfigureAwait(false);
            if (account is null)
            {
                return AccountSupport.NotFound();
            }

            if (account.Status == AccountCatalogue.Withdrawn)
            {
                return AccountSupport.Withdrawn();
            }

            var current = await db.AccountMembers.Where(m => m.AccountId == joinId && m.RemovedAt == null).Select(m => m.PartyId).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (row.PartyId != account.HolderPartyId && !current.Contains(row.PartyId))
            {
                if (current.Count >= options.Value.AccountMemberLimit)
                {
                    return new DomainError(ErrorCode.For(ModuleCode.PTY, "MEMBER-LIMIT"), $"An account can have at most {options.Value.AccountMemberLimit} members.");
                }

                if (await RestructureSupport.InOtherHouseholdAsync(db, account, row.PartyId, null, cancellationToken).ConfigureAwait(false))
                {
                    return new DomainError(ErrorCode.For(ModuleCode.PTY, "MEMBER-IN-USE"), "The party already belongs to another household account.");
                }

                var member = new AccountMemberRow
                {
                    MemberId = Guid.CreateVersion7(), AccountId = joinId, LegalEntityId = legalEntity, PartyId = row.PartyId, MemberRole = row.MemberRole ?? "OTHER",
                    AddedOn = row.EffectiveDate, AddedAt = now, CreatedBy = context.Actor.ToString(),
                };
                db.AccountMembers.Add(member);
                db.LifeEventEffects.Add(new LifeEventEffectRow
                {
                    EffectId = Guid.CreateVersion7(), LifeEventId = row.LifeEventId, Kind = LifeEventSupport.MemberAdded, AccountId = joinId, PartyId = row.PartyId, MemberId = member.MemberId,
                });
            }
        }
        else if (row.EventType is "DIVORCE" or "DEATH")
        {
            var query = db.AccountMembers.Where(m => m.PartyId == row.PartyId && m.RemovedAt == null);
            query = row.AccountId is { } leaveId
                ? query.Where(m => m.AccountId == leaveId)
                : query.Where(m => db.Accounts.Any(a => a.AccountId == m.AccountId && a.AccountType == AccountCatalogue.Household && a.Status != AccountCatalogue.Withdrawn));
            foreach (var member in await query.ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                member.RemovedAt = now;
                db.LifeEventEffects.Add(new LifeEventEffectRow
                {
                    EffectId = Guid.CreateVersion7(), LifeEventId = row.LifeEventId, Kind = LifeEventSupport.MemberRemoved, AccountId = member.AccountId, PartyId = row.PartyId,
                    MemberId = member.MemberId,
                });
            }
        }

        row.Status = LifeEventSupport.Completed;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        LifeEventSupport.Publish(events, row, reversed: false);
        return new LifeEventCompleteResponse { LifeEvent = await LifeEventSupport.ViewAsync(db, row, cancellationToken).ConfigureAwait(false), CreatedActivities = [] };
    }
}

/// <summary>
/// Reverses a life event: a STARTED one is cancelled, a COMPLETED one gets its recorded membership changes undone (added members leave again,
/// removed members come back unless they have meanwhile rejoined or the account was withdrawn).
/// </summary>
internal sealed class ReverseLifeEventHandler(PartyDbContext db, RequestContext context, IClock clock, IEventPublisher events, PartyProtection protection)
    : ICommandHandler<ReverseLifeEvent, LifeEventReverseResponse>
{
    public async Task<Result<LifeEventReverseResponse>> HandleAsync(ReverseLifeEvent command, CancellationToken cancellationToken)
    {
        var legalEntity = protection.Current(context);
        var id = command.Request.LifeEventId;
        var row = await db.LifeEvents.SingleOrDefaultAsync(e => e.LegalEntityId == legalEntity && e.LifeEventId == id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return LifeEventSupport.NotFound();
        }

        if (row.Status is not (LifeEventSupport.Started or LifeEventSupport.Completed))
        {
            return LifeEventSupport.WrongState(row.Status);
        }

        var now = clock.Now;
        var wasCompleted = row.Status == LifeEventSupport.Completed;
        if (wasCompleted)
        {
            var effects = await db.LifeEventEffects.Where(x => x.LifeEventId == row.LifeEventId).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var effect in effects)
            {
                var member = await db.AccountMembers.SingleOrDefaultAsync(m => m.MemberId == effect.MemberId, cancellationToken).ConfigureAwait(false);
                if (member is null)
                {
                    continue;
                }

                if (effect.Kind == LifeEventSupport.MemberAdded)
                {
                    member.RemovedAt ??= now;
                    continue;
                }

                var withdrawn = await db.Accounts.AnyAsync(a => a.AccountId == effect.AccountId && a.Status == AccountCatalogue.Withdrawn, cancellationToken).ConfigureAwait(false);
                var rejoined = await db.AccountMembers.AnyAsync(m => m.AccountId == effect.AccountId && m.PartyId == effect.PartyId && m.RemovedAt == null, cancellationToken).ConfigureAwait(false);
                if (!withdrawn && !rejoined)
                {
                    member.RemovedAt = null;
                }
            }
        }

        row.Status = LifeEventSupport.Reversed;
        row.ReverseReason = command.Request.Reason;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (wasCompleted)
        {
            LifeEventSupport.Publish(events, row, reversed: true);
        }

        return new LifeEventReverseResponse { LifeEvent = await LifeEventSupport.ViewAsync(db, row, cancellationToken).ConfigureAwait(false), CreatedActivities = [] };
    }
}

/// <summary>Audit facts of the life event commands: the event only, no personal values.</summary>
internal sealed class LifeEventAuditor :
    ICommandAuditor<StartLifeEvent, LifeEventStartResponse>,
    ICommandAuditor<CompleteLifeEvent, LifeEventCompleteResponse>,
    ICommandAuditor<ReverseLifeEvent, LifeEventReverseResponse>
{
    public CommandAuditFacts Describe(StartLifeEvent command, Result<LifeEventStartResponse>? result) => Facts(result is { IsSuccess: true } ok ? ok.Value.LifeEvent : null);

    public CommandAuditFacts Describe(CompleteLifeEvent command, Result<LifeEventCompleteResponse>? result) => Facts(result is { IsSuccess: true } ok ? ok.Value.LifeEvent : null);

    public CommandAuditFacts Describe(ReverseLifeEvent command, Result<LifeEventReverseResponse>? result) => Facts(result is { IsSuccess: true } ok ? ok.Value.LifeEvent : null);

    private static CommandAuditFacts Facts(LifeEventView? view) => view is null
        ? new CommandAuditFacts()
        : new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PTY, "LifeEvent", view.LifeEventId.ToString("D")),
            BusinessKeys = BusinessKeys.Empty.With("partyId", view.PartyId.Value.ToString()),
        };
}
