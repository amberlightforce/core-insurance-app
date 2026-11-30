using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Modules.Policy.Domain;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Modules.Policy.Services;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Common;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Policy.Commands.PolicyMove;

/// <summary><c>pol.PolicyMove.execute</c>: re-point policies to another account without a financial transaction (BO-POL-15, REQ-POL-233).</summary>
internal sealed record ExecutePolicyMove(PolicyMoveExecuteRequest Request) : ICommand<PolicyMoveExecuteResponse>;

internal sealed class ExecutePolicyMoveValidator : AbstractValidator<ExecutePolicyMove>
{
    public const int MaxPolicies = 200;

    public ExecutePolicyMoveValidator()
    {
        RuleFor(c => c.Request.PolicyIds).NotNull().WithErrorCode("POLICIES_REQUIRED");
        RuleFor(c => c.Request.PolicyIds).Must(ids => ids.Count is >= 1 and <= MaxPolicies).When(c => c.Request.PolicyIds is not null).WithErrorCode("POLICIES_REQUIRED");
        RuleFor(c => c.Request.PolicyIds).Must(ids => ids.All(g => g.Value != Guid.Empty)).When(c => c.Request.PolicyIds is not null).WithErrorCode("POLICY_ID_INVALID");
        RuleFor(c => c.Request.TargetAccountId.Value).NotEmpty().WithErrorCode("TARGET_REQUIRED");
        RuleFor(c => c.Request.Reason).MaximumLength(200);
    }
}

/// <summary>
/// Executes a policy move (REQ-POL-233; PTY merge/split/move requests, BO-PTY-13): every listed policy gets the target account (the policy row is frozen, so the move is a history row that the policy reads prefer over <c>policy.account_id</c>), nothing is
/// charged or credited. All or none: a missing policy, a withdrawn target or any open job (draft, quoted or scheduled) on one policy refuses
/// the whole request (<c>POL-ERR-OPEN-JOB</c>). Policies already on the target are reported unchanged (a replay is a no-op). Each move is kept
/// in <c>pol.policy_account_move</c> (old account, new account, request) and publishes <c>PolicyMoved</c> (BIL, CMP, DAT, PTY). With a
/// <c>targetBillingAccountId</c> the terms of the policy follow through <c>bil.BillingAccount.moveTerm</c> (invoices and balances move).
/// The policyholder party is not changed: a new holder is a policy change, not a move.
/// TODO(hardening): choose the BIL target account from the PTY account instead of taking it as input; effective-dated moves; moves of policies
/// with an open claim or a pending DSAR restriction; a policy that had no account is reported with an all-zero old account.
/// </summary>
internal sealed class ExecutePolicyMoveHandler(
    PolicyDbContext db,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IClock clock,
    IEventPublisher events,
    IOptions<PolicyOptions> options,
    Dependency<IPartyAccountService> accounts,
    Dependency<IBillingBillingAccountService> billing)
    : ICommandHandler<ExecutePolicyMove, PolicyMoveExecuteResponse>
{
    public async Task<Result<PolicyMoveExecuteResponse>> HandleAsync(ExecutePolicyMove command, CancellationToken cancellationToken)
    {
        return await ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<PolicyMoveExecuteResponse>> ExecuteAsync(ExecutePolicyMove command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var targetAccount = request.TargetAccountId;

        var refused = await TargetAsync(targetAccount, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        var open = new[] { Codes.Of(JobState.Draft), Codes.Of(JobState.Quoted), Codes.Of(JobState.Scheduled) };
        var moved = new List<(PolicyId Policy, AccountId? Old, Instant At)>();
        var unchanged = new List<Guid>();
        foreach (var policyId in request.PolicyIds.Distinct().OrderBy(p => p.Value))
        {
            var locked = await PolicyWriteLock.AcquireAsync(db, clock, options.Value.LockWait, legalEntity, policyId, cancellationToken).ConfigureAwait(false);
            if (locked.IsFailure)
            {
                return locked.Error!;
            }

            var policy = await db.Policies.AsNoTracking().SingleAsync(p => p.PolicyId == policyId && p.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);

            // pol.policy is frozen (D-SL3-03): the account it was issued on stays, the current account is the latest move.
            var current = await db.AccountMoves.AsNoTracking().Where(m => m.PolicyId == policyId).OrderByDescending(m => m.MovedAt).ThenByDescending(m => m.MoveId)
                .Select(m => (AccountId?)m.ToAccountId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? policy.AccountId;
            if (current == targetAccount)
            {
                unchanged.Add(policyId.Value);
                continue;
            }

            if (await db.Jobs.AsNoTracking().AnyAsync(j => j.PolicyId == policyId && j.LegalEntityId == legalEntity && open.Contains(j.State), cancellationToken).ConfigureAwait(false))
            {
                return DomainError.Of(ModuleCode.POL, "OPEN-JOB", "The policy has an open job (draft, quote or scheduled change); finish or withdraw it before moving the policy.");
            }

            var old = current;
            db.AccountMoves.Add(new PolicyAccountMoveRow
            {
                MoveId = Guid.CreateVersion7(), LegalEntityId = legalEntity, PolicyId = policyId, FromAccountId = old, ToAccountId = targetAccount,
                RequestRef = request.RequestRef, Reason = request.Reason, MovedAt = locked.Value, MovedBy = context.Actor.ToString(),
            });
            moved.Add((policyId, old, locked.Value));
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var termsMoved = 0;
        if (request.TargetBillingAccountId is { } billingTarget && !context.DryRun)
        {
            foreach (var (policyId, _, _) in moved)
            {
                var termIds = await db.Terms.AsNoTracking().Where(t => t.PolicyId == policyId && t.RecordedTo == null).Select(t => t.TermId).Distinct().ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                foreach (var termId in termIds)
                {
                    var outcome = await MoveBillingAsync(termId, billingTarget, request.Reason, cancellationToken).ConfigureAwait(false);
                    if (outcome.IsFailure)
                    {
                        return outcome.Error!;
                    }

                    termsMoved += outcome.Value ? 1 : 0;
                }
            }
        }

        var map = new List<RepointMapItem>();
        foreach (var (policyId, old, at) in moved)
        {
            var from = (old?.Value ?? Guid.Empty).ToString("D");
            var item = new RepointMapItem { Reference = ObjectRef.For(ModuleCode.POL, "Policy", policyId), From = from, To = targetAccount.Value.ToString("D") };
            map.Add(item);
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(PolicyMovedV1.Descriptor), "Policy", policyId.Value.ToString(),
                new PolicyMovedV1 { OldAccountId = old ?? new AccountId(Guid.Empty), NewAccountId = targetAccount, RepointMap = [item] },
                BusinessKeys.Empty.With("policyId", policyId.Value.ToString()))
            {
                OccurredAt = at,
            });
        }

        return new PolicyMoveExecuteResponse
        {
            RePointMap = map, MovedPolicyIds = [.. moved.Select(m => m.Policy.Value)], UnchangedPolicyIds = unchanged, BillingTermsMoved = termsMoved,
        };
    }

    /// <summary>The target must be a PTY account that is not withdrawn of this legal entity; null when it is.</summary>
    private async Task<DomainError?> TargetAsync(AccountId targetAccount, CancellationToken cancellationToken)
    {
        try
        {
            var found = await accounts.Value.GetAsync(targetAccount.Value.ToString("D"), cancellationToken).ConfigureAwait(false);
            return found.Account.Status != AccountView.StatusValue.Withdrawn
                ? null
                : new DomainError(ErrorCode.For(ModuleCode.POL, PolicyErrorNames.Validation), "The target account is withdrawn.")
                {
                    FieldErrors = [new FieldError("targetAccountId", "TARGET_WITHDRAWN", "TARGET_WITHDRAWN")],
                };
        }
        catch (DomainException ex) when (ex.Error.Code.Module == ModuleCode.PTY && ex.Error.Code.Name.EndsWith("NOT-FOUND", StringComparison.Ordinal))
        {
            return new DomainError(ErrorCode.For(ModuleCode.POL, PolicyErrorNames.Validation), "The target account does not exist.")
            {
                FieldErrors = [new FieldError("targetAccountId", "TARGET_NOT_FOUND", "TARGET_NOT_FOUND")],
            };
        }
    }

    /// <summary>Moves one term to the target billing account; false when the term has no billing plan yet (nothing to move).</summary>
    private async Task<Result<bool>> MoveBillingAsync(PolicyTermId termId, Guid billingTarget, string? reason, CancellationToken cancellationToken)
    {
        try
        {
            await billing.Value.MoveTermAsync(
                new BillingAccountMoveTermRequest
                {
                    TermId = termId, TargetBillingAccountId = billingTarget, BilledItems = BillingAccountMoveTermRequest.BilledItemsValue.Move, Reason = reason ?? "Policy move",
                },
                new CommandOptions(JobSupport.Derived(context.IdempotencyKey, "bil.BillingAccount.moveTerm:" + termId.Value.ToString("N"))),
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DomainException ex) when (ex.Error.Code.Module == ModuleCode.BIL && ex.Error.Code.Name.EndsWith("NOT-FOUND", StringComparison.Ordinal)
                                         && ex.Error.Detail?.Contains("policy term", StringComparison.OrdinalIgnoreCase) == true)
        {
            return false;
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

/// <summary>Audit facts of <c>pol.PolicyMove.execute</c>.</summary>
internal sealed class ExecutePolicyMoveAuditor : ICommandAuditor<ExecutePolicyMove, PolicyMoveExecuteResponse>
{
    public CommandAuditFacts Describe(ExecutePolicyMove command, Result<PolicyMoveExecuteResponse>? result)
    {
        var facts = new CommandAuditFacts { ObjectRef = new ObjectRef(ModuleCode.POL, "Account", command.Request.TargetAccountId.Value.ToString("D")) };
        return result is { IsSuccess: true } success
            ? facts with
            {
                BusinessKeys = BusinessKeys.Empty.With("accountId", command.Request.TargetAccountId.Value.ToString()),
                Changes = AuditDiff.Compute(null, new { moved = success.Value.MovedPolicyIds, unchanged = success.Value.UnchangedPolicyIds, requestRef = command.Request.RequestRef }),
            }
            : facts;
    }
}

/// <summary>Registration of the policy-move command (BO-POL-15); <c>PolicyModule</c> appends one call.</summary>
internal static class PolicyMoveRegistration
{
    public static IServiceCollection AddPolicyMoveCommands(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IValidator<ExecutePolicyMove>, ExecutePolicyMoveValidator>();
        services.AddCommandAuditor<ExecutePolicyMove, PolicyMoveExecuteResponse, ExecutePolicyMoveAuditor>();
        services.AddCommand<ExecutePolicyMove, PolicyMoveExecuteResponse, ExecutePolicyMoveHandler>(CommandDescriptor.For("pol.PolicyMove.execute") with { SupportsDryRun = true });
        return services;
    }
}
