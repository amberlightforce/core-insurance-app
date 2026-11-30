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

/// <summary><c>pty.Account.merge</c> (BO-PTY-13).</summary>
internal sealed record MergeAccounts(AccountMergeRequest Request) : ICommand<AccountMergeResponse>;

/// <summary><c>pty.Account.split</c>.</summary>
internal sealed record SplitAccount(AccountSplitRequest Request) : ICommand<AccountSplitResponse>;

/// <summary><c>pty.Account.requestPolicyMove</c>.</summary>
internal sealed record RequestPolicyMove(AccountRequestPolicyMoveRequest Request) : ICommand<AccountRequestPolicyMoveResponse>;

internal sealed class MergeAccountsValidator : AbstractValidator<MergeAccounts>
{
    public MergeAccountsValidator()
    {
        RuleFor(c => c.Request.SourceAccountId.Value).NotEmpty();
        RuleFor(c => c.Request.TargetAccountId.Value).NotEmpty();
    }
}

internal sealed class SplitAccountValidator : AbstractValidator<SplitAccount>
{
    public SplitAccountValidator()
    {
        RuleFor(c => c.Request.SourceAccountId.Value).NotEmpty();
        RuleFor(c => c.Request.TargetAccountId.Value).NotEmpty();
        RuleFor(c => c.Request.MemberPartyIds).NotEmpty();
    }
}

internal sealed class RequestPolicyMoveValidator : AbstractValidator<RequestPolicyMove>
{
    public RequestPolicyMoveValidator()
    {
        RuleFor(c => c.Request.SourceAccountId.Value).NotEmpty();
        RuleFor(c => c.Request.TargetAccountId.Value).NotEmpty();
        RuleFor(c => c.Request.PolicyIds).NotEmpty();
    }
}

/// <summary>Shared guards, member moves and the request record of merge, split and policy-move requests.</summary>
internal static class RestructureSupport
{
    public const string Requested = "REQUESTED";
    public const string Done = "COMPLETED";

    public static async Task<bool> InOtherHouseholdAsync(PartyDbContext db, AccountRow target, PartyId party, AccountId? ignoreAccount, CancellationToken cancellationToken) =>
        target.AccountType == AccountCatalogue.Household
        && await db.AccountMembers.AnyAsync(
            m => m.PartyId == party && m.RemovedAt == null && m.AccountId != target.AccountId && (ignoreAccount == null || m.AccountId != ignoreAccount)
                && db.Accounts.Any(o => o.AccountId == m.AccountId && o.AccountType == AccountCatalogue.Household && o.Status != AccountCatalogue.Withdrawn),
            cancellationToken).ConfigureAwait(false);

    /// <summary>Loads both accounts and refuses a withdrawn or identical pair and an open request on the source (PTY-ERR-OPEN-JOB).</summary>
    public static async Task<Result<(AccountRow Source, AccountRow Target)>> GuardAsync(
        PartyDbContext db, LegalEntityId legalEntity, AccountId sourceId, AccountId targetId, CancellationToken cancellationToken)
    {
        if (sourceId == targetId)
        {
            return RoleSupport.Invalid("targetAccountId", "SAME_ACCOUNT", "The source and the target account must differ.");
        }

        var source = await AccountSupport.LoadAsync(db, legalEntity, sourceId, cancellationToken).ConfigureAwait(false);
        var target = await AccountSupport.LoadAsync(db, legalEntity, targetId, cancellationToken).ConfigureAwait(false);
        if (source is null || target is null)
        {
            return AccountSupport.NotFound();
        }

        if (source.Status == AccountCatalogue.Withdrawn || target.Status == AccountCatalogue.Withdrawn)
        {
            return AccountSupport.Withdrawn();
        }

        if (await db.AccountRestructures.AnyAsync(r => r.SourceAccountId == sourceId && r.Status == Requested, cancellationToken).ConfigureAwait(false))
        {
            return DomainError.Of(ModuleCode.PTY, "OPEN-JOB", "The source account still has an open merge, split or policy-move request.");
        }

        return (source, target);
    }

    /// <summary>
    /// Moves the parties from the source to the target: the source membership ends (the holder has none) and a membership with the same role starts in
    /// the target, unless the party already is the target's holder or a member. Returns the parties that moved, or the refusal.
    /// </summary>
    public static async Task<Result<List<Guid>>> MoveMembersAsync(
        PartyDbContext db, IOptions<PartyOptions> options, RequestContext context, IClock clock, AccountRow source, AccountRow target, IReadOnlyList<PartyId> parties,
        CancellationToken cancellationToken)
    {
        var now = clock.Now;
        var today = RoleSupport.Today(clock);
        var sourceMembers = await db.AccountMembers.Where(m => m.AccountId == source.AccountId && m.RemovedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        var targetMembers = await db.AccountMembers.Where(m => m.AccountId == target.AccountId && m.RemovedAt == null).Select(m => m.PartyId).ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var count = targetMembers.Count;
        var moved = new List<Guid>();
        foreach (var party in parties.Distinct())
        {
            var asMember = sourceMembers.SingleOrDefault(m => m.PartyId == party);
            if (asMember is null && party != source.HolderPartyId)
            {
                return RoleSupport.Invalid("memberPartyIds", "NOT_A_MEMBER", "A chosen party is not a current member of the source account.");
            }

            if (asMember is not null)
            {
                asMember.RemovedAt = now;
            }

            if (party == target.HolderPartyId || targetMembers.Contains(party))
            {
                moved.Add(party.Value);
                continue;
            }

            if (count >= options.Value.AccountMemberLimit)
            {
                return new DomainError(ErrorCode.For(ModuleCode.PTY, "MEMBER-LIMIT"), $"An account can have at most {options.Value.AccountMemberLimit} members.");
            }

            if (await InOtherHouseholdAsync(db, target, party, source.AccountId, cancellationToken).ConfigureAwait(false))
            {
                return new DomainError(ErrorCode.For(ModuleCode.PTY, "MEMBER-IN-USE"), "The party already belongs to another household account.");
            }

            db.AccountMembers.Add(new AccountMemberRow
            {
                MemberId = Guid.CreateVersion7(), AccountId = target.AccountId, LegalEntityId = target.LegalEntityId, PartyId = party,
                MemberRole = asMember?.MemberRole ?? "OTHER", AddedOn = today, AddedAt = now, CreatedBy = context.Actor.ToString(),
            });
            count++;
            moved.Add(party.Value);
        }

        return moved;
    }

    /// <summary>Stores the request, raises the WRK task for the policies and publishes <c>PolicyMoveRequested</c>.</summary>
    public static async Task<AccountRestructureView> RecordAsync(
        PartyDbContext db, RequestContext context, IClock clock, IEventPublisher events, PartyWorkTasks tasks, string kind, AccountRow source, AccountRow target,
        IReadOnlyList<PolicyId> policies, List<Guid> moved, CancellationToken cancellationToken)
    {
        var now = clock.Now;
        var today = RoleSupport.Today(clock);
        var row = new AccountRestructureRow
        {
            RequestId = Guid.CreateVersion7(), LegalEntityId = source.LegalEntityId, Kind = kind, Status = policies.Count > 0 ? Requested : Done,
            SourceAccountId = source.AccountId, TargetAccountId = target.AccountId, PolicyIds = [.. policies.Select(p => p.Value).Distinct()], MovedPartyIds = [.. moved],
            RequestedOn = today, RequestedBy = context.Actor.ToString(), RequestedAt = now,
        };
        if (row.PolicyIds.Length > 0 && !context.DryRun)
        {
            row.WorkActivityRef = await tasks.RaiseAsync(
                PartyWorkTasks.PolicyMovePattern, new ObjectRef(ModuleCode.PTY, "AccountRestructure", row.RequestId.ToString("D")),
                $"{kind}:{source.AccountNumber}->{target.AccountNumber}", cancellationToken).ConfigureAwait(false);
        }

        db.AccountRestructures.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (row.PolicyIds.Length > 0)
        {
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(PolicyMoveRequestedV1.Descriptor), "Account", source.AccountId.Value.ToString(),
                new PolicyMoveRequestedV1
                {
                    RequestId = row.RequestId, PolicyIds = [.. row.PolicyIds.Select(g => new PolicyId(g))], SourceAccountId = source.AccountId, TargetAccountId = target.AccountId,
                    EffectiveDate = today,
                },
                BusinessKeys.Empty.With("accountId", source.AccountId.Value.ToString()).With("requestId", row.RequestId.ToString())));
        }

        return View(row);
    }

    public static AccountRestructureView View(AccountRestructureRow r) => new()
    {
        RequestId = r.RequestId,
        Kind = r.Kind switch { "MERGE" => AccountRestructureView.KindValue.Merge, "SPLIT" => AccountRestructureView.KindValue.Split, _ => AccountRestructureView.KindValue.PolicyMove },
        Status = r.Status == Requested ? AccountRestructureView.StatusValue.Requested : AccountRestructureView.StatusValue.Completed,
        SourceAccountId = r.SourceAccountId,
        TargetAccountId = r.TargetAccountId,
        PolicyIds = [.. r.PolicyIds.Select(g => new PolicyId(g))],
        MovedMemberPartyIds = r.MovedPartyIds,
        WorkActivityRef = r.WorkActivityRef,
        RequestedOn = r.RequestedOn,
    };

    public static CommandAuditFacts Facts(AccountRestructureView? view) => view is null
        ? new CommandAuditFacts()
        : new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PTY, "Account", view.SourceAccountId.Value.ToString("D")),
            BusinessKeys = BusinessKeys.Empty.With("accountId", view.SourceAccountId.Value.ToString()),
        };
}

/// <summary>
/// Merges the source account into the target: every member and the holder of the source become members of the target now. The listed
/// policies go to WRK as a policy-move task (<c>pol.PolicyMove.execute</c> does the move); without policies the source is withdrawn at once.
/// The source is withdrawn when POL confirms every listed policy (<c>PolicyMovedHandler</c>, BO-POL-15). TODO(hardening): merge is not reversible yet.
/// </summary>
internal sealed class MergeAccountsHandler(
    PartyDbContext db, RequestContext context, IClock clock, IEventPublisher events, PartyProtection protection, IOptions<PartyOptions> options, PartyWorkTasks tasks)
    : ICommandHandler<MergeAccounts, AccountMergeResponse>
{
    public async Task<Result<AccountMergeResponse>> HandleAsync(MergeAccounts command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var guard = await RestructureSupport.GuardAsync(db, protection.Current(context), request.SourceAccountId, request.TargetAccountId, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard.Error!;
        }

        var (source, target) = guard.Value;
        var members = await db.AccountMembers.Where(m => m.AccountId == source.AccountId && m.RemovedAt == null).Select(m => m.PartyId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var parties = new List<PartyId>(members) { source.HolderPartyId };
        var moved = await RestructureSupport.MoveMembersAsync(db, options, context, clock, source, target, parties, cancellationToken).ConfigureAwait(false);
        if (moved.IsFailure)
        {
            return moved.Error!;
        }

        var policies = request.PolicyIds ?? [];
        var now = clock.Now;
        if (policies.Count == 0)
        {
            var today = RoleSupport.Today(clock);
            await AccountSupport.EndHolderRoleAsync(db, events, source, source.HolderPartyId, today, now, context.Actor.ToString(), cancellationToken).ConfigureAwait(false);
            var old = source.Status;
            source.Status = AccountCatalogue.Withdrawn;
            source.WithdrawnOn = today;
            source.WithdrawReason = $"Merged into {target.AccountNumber}";
            source.RecordVersion++;
            source.UpdatedAt = now;
            AccountSupport.PublishStatus(events, source, old);
        }

        var view = await RestructureSupport.RecordAsync(db, context, clock, events, tasks, "MERGE", source, target, policies, moved.Value, cancellationToken).ConfigureAwait(false);
        events.Publish(new OutgoingEvent(
            EventDescriptor.From(AccountMergedV1.Descriptor), "Account", source.AccountId.Value.ToString(),
            new AccountMergedV1 { SourceAccountId = source.AccountId, TargetAccountId = target.AccountId, PolicyIds = view.PolicyIds, Reversal = false },
            BusinessKeys.Empty.With("accountId", source.AccountId.Value.ToString())));
        return new AccountMergeResponse { Request = view };
    }
}

/// <summary>Splits an account: only the chosen members move to the (existing) target; the others stay. Listed policies go to WRK.</summary>
internal sealed class SplitAccountHandler(
    PartyDbContext db, RequestContext context, IClock clock, IEventPublisher events, PartyProtection protection, IOptions<PartyOptions> options, PartyWorkTasks tasks)
    : ICommandHandler<SplitAccount, AccountSplitResponse>
{
    public async Task<Result<AccountSplitResponse>> HandleAsync(SplitAccount command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var guard = await RestructureSupport.GuardAsync(db, protection.Current(context), request.SourceAccountId, request.TargetAccountId, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard.Error!;
        }

        var (source, target) = guard.Value;
        var chosen = request.MemberPartyIds.Select(g => new PartyId(g)).ToList();
        if (chosen.Contains(source.HolderPartyId))
        {
            return RoleSupport.Invalid("memberPartyIds", "HOLDER_CANNOT_MOVE", "The holder stays on the source account; change the holder first.");
        }

        var moved = await RestructureSupport.MoveMembersAsync(db, options, context, clock, source, target, chosen, cancellationToken).ConfigureAwait(false);
        if (moved.IsFailure)
        {
            return moved.Error!;
        }

        var view = await RestructureSupport.RecordAsync(
            db, context, clock, events, tasks, "SPLIT", source, target, request.PolicyIds ?? [], moved.Value, cancellationToken).ConfigureAwait(false);
        return new AccountSplitResponse { Request = view };
    }
}

/// <summary>Asks for policies to be re-pointed to another account: stores the request and raises the WRK task; POL executes the move.</summary>
internal sealed class RequestPolicyMoveHandler(
    PartyDbContext db, RequestContext context, IClock clock, IEventPublisher events, PartyProtection protection, PartyWorkTasks tasks)
    : ICommandHandler<RequestPolicyMove, AccountRequestPolicyMoveResponse>
{
    public async Task<Result<AccountRequestPolicyMoveResponse>> HandleAsync(RequestPolicyMove command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var guard = await RestructureSupport.GuardAsync(db, protection.Current(context), request.SourceAccountId, request.TargetAccountId, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard.Error!;
        }

        var (source, target) = guard.Value;
        var view = await RestructureSupport.RecordAsync(db, context, clock, events, tasks, "POLICY_MOVE", source, target, request.PolicyIds, [], cancellationToken).ConfigureAwait(false);
        return new AccountRequestPolicyMoveResponse { Request = view };
    }
}

/// <summary>Audit facts of the restructure commands: the source account only.</summary>
internal sealed class AccountRestructureAuditor :
    ICommandAuditor<MergeAccounts, AccountMergeResponse>,
    ICommandAuditor<SplitAccount, AccountSplitResponse>,
    ICommandAuditor<RequestPolicyMove, AccountRequestPolicyMoveResponse>
{
    public CommandAuditFacts Describe(MergeAccounts command, Result<AccountMergeResponse>? result) => RestructureSupport.Facts(result is { IsSuccess: true } ok ? ok.Value.Request : null);

    public CommandAuditFacts Describe(SplitAccount command, Result<AccountSplitResponse>? result) => RestructureSupport.Facts(result is { IsSuccess: true } ok ? ok.Value.Request : null);

    public CommandAuditFacts Describe(RequestPolicyMove command, Result<AccountRequestPolicyMoveResponse>? result) =>
        RestructureSupport.Facts(result is { IsSuccess: true } ok ? ok.Value.Request : null);
}
