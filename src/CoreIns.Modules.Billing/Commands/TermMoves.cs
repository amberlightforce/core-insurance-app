using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Domain;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Services;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.Commands;

/// <summary><c>bil.BillingAccount.attachTerm</c>: re-points a term without billing history to another account (BO-BIL-02).</summary>
internal sealed record AttachTermToAccount(BillingAccountAttachTermRequest Request) : ICommand<BillingAccountTermMoveResult>;

/// <summary><c>bil.BillingAccount.moveTerm</c>: moves a term with its invoices and ledger balances to another account (BO-BIL-02).</summary>
internal sealed record MoveTerm(BillingAccountMoveTermRequest Request) : ICommand<BillingAccountTermMoveResult>;

internal sealed class AttachTermToAccountValidator : AbstractValidator<AttachTermToAccount>
{
    public AttachTermToAccountValidator()
    {
        RuleFor(c => c.Request.TermId.Value).NotEmpty();
        RuleFor(c => c.Request.TargetBillingAccountId).NotEmpty();
        RuleFor(c => c.Request.Reason).MaximumLength(200);
    }
}

internal sealed class MoveTermValidator : AbstractValidator<MoveTerm>
{
    public MoveTermValidator()
    {
        RuleFor(c => c.Request.TermId.Value).NotEmpty();
        RuleFor(c => c.Request.TargetBillingAccountId).NotEmpty();
        RuleFor(c => c.Request.Reason).MaximumLength(200);
    }
}

/// <summary>
/// Moves a policy term between billing accounts (BO-BIL-02, REQ-BIL-031, REQ-BIL-228). The plan instance (and so every future charge, invoice and
/// instalment of the term) follows the target. With <c>MOVE</c> the term's invoices are re-pointed and the term's ledger balances (unbilled, billed,
/// tax and levy payables and the premium clearings, per ledger account) are carried over in one <c>TERM_MOVED</c> entry: per account a leg that takes the
/// net balance out of the source through the transfer clearing LA-20 and one that puts it on the target; LA-20 nets to zero within the entry. The
/// entry is a FIN memo (the GL does not change) and is left out of the LA-02 control total. Refused while the term has allocated receipts (unallocate
/// first, BO-BIL-07), credit applications, write-offs or a submitted direct debit. The same move twice is a no-op.
/// TODO(hardening): effective-dated moves, delinquency cases and mandates of the source account, a four-eyes approval above a balance limit, and
/// credit notes already applied or refunded (refused today).
/// </summary>
internal static class TermMover
{
    public static async Task<Result<BillingAccountTermMoveResult>> RunAsync(
        BillingDbContext db, LedgerWriter ledger, PolicyTermId termId, Guid targetGuid, bool attachOnly, bool leaveBilled, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        var targetId = new BillingAccountId(targetGuid);

        // Serialise with intake and billing of the term (same key as TermBilling.LockTermAsync).
        var lockKey = BitConverter.ToInt64(termId.Value.ToByteArray(), 8);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})", cancellationToken).ConfigureAwait(false);

        var plan = await db.PlanInstances.SingleOrDefaultAsync(p => p.TermId == termId && p.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            return BillingErrors.NotFound("policy term");
        }

        var sourceId = plan.BillingAccountId;
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.LegalEntityId == legalEntity && (a.BillingAccountId == sourceId || a.BillingAccountId == targetId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var target = accounts.SingleOrDefault(a => a.BillingAccountId == targetId);
        var source = accounts.SingleOrDefault(a => a.BillingAccountId == sourceId);
        if (target is null || source is null)
        {
            return BillingErrors.NotFound("billing account");
        }

        if (sourceId == targetId)
        {
            return Outcome(termId, sourceId, targetId, moved: false, 0, [], null);
        }

        if (source.Currency != target.Currency)
        {
            return DomainError.Of(ModuleCode.BIL, "CURRENCY", $"The accounts are kept in {source.Currency} and {target.Currency}; a term moves between accounts of one currency.");
        }

        if (target.Status != Codes.Of(BillingAccountStatus.Active))
        {
            return AccountRules.NotEligible($"The target account is {target.Status}; a term moves to an Active account.");
        }

        var invoices = await db.Invoices.AsNoTracking().Where(i => i.TermId == termId).Select(i => i.InvoiceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var termLines = await db.LedgerLines.AsNoTracking()
            .Where(l => l.TermId == termId && l.BillingAccountId == sourceId)
            .GroupBy(l => new { l.AccountCode, l.Side })
            .Select(g => new { g.Key.AccountCode, g.Key.Side, Sum = g.Sum(l => l.Amount) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var debit = Codes.Of(LedgerSide.Debit);
        var net = termLines.GroupBy(l => l.AccountCode)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Side == debit ? l.Sum : -l.Sum), StringComparer.Ordinal);

        if (attachOnly)
        {
            if (invoices.Count > 0 || termLines.Count > 0)
            {
                return AccountRules.NotEligible("The term already has invoices or ledger lines; use bil.BillingAccount.moveTerm to move it with its balances.");
            }
        }
        else if (leaveBilled)
        {
            if (net.GetValueOrDefault(LedgerAccounts.WrittenUnbilled) != 0m)
            {
                return AccountRules.NotEligible("The term has unbilled amounts on the source account; move them with the term (billedItems MOVE).");
            }
        }
        else if (await BlockerAsync(db, termId, invoices, net, cancellationToken).ConfigureAwait(false) is { } blocker)
        {
            return blocker;
        }

        var currency = Currency.FromCode(source.Currency);
        var legs = new List<PostingLeg>();
        var balances = new List<TermMovedBalance>();
        var movesBalances = !attachOnly && !leaveBilled;
        if (movesBalances)
        {
            foreach (var (code, value) in net.Where(n => n.Value != 0m).OrderBy(n => n.Key, StringComparer.Ordinal))
            {
                var amount = new Money(Math.Abs(value), currency);
                var outRule = await ledger.RuleAsync(ledger.Key(EntryTypes.TermMoved, RuleQualifiers.Any, $"OUT:{code}"), cancellationToken).ConfigureAwait(false);
                var inRule = await ledger.RuleAsync(ledger.Key(EntryTypes.TermMoved, RuleQualifiers.Any, $"IN:{code}"), cancellationToken).ConfigureAwait(false);
                if (outRule.IsFailure || inRule.IsFailure)
                {
                    return (outRule.IsFailure ? outRule.Error : inRule.Error)!;
                }

                // A debit balance leaves the source by crediting it (OUT) and arrives by debiting the target (IN); a credit balance the other way round.
                var (sourceRule, targetRule) = value > 0 ? (outRule.Value, inRule.Value) : (inRule.Value, outRule.Value);
                legs.Add(new PostingLeg(sourceRule, amount, Dimensions(sourceId, plan)));
                legs.Add(new PostingLeg(targetRule, amount, Dimensions(targetId, plan)));
                balances.Add(new TermMovedBalance
                {
                    Account = code,
                    Amount = amount,
                    SourceSide = value > 0 ? TermMovedBalance.SourceSideValue.Debit : TermMovedBalance.SourceSideValue.Credit,
                });
            }
        }

        Guid? entryId = null;
        if (legs.Count > 0)
        {
            var lineage = BusinessKeys.Empty.With("sourceBillingAccountId", sourceId.Value.ToString()).With("targetBillingAccountId", targetId.Value.ToString())
                .With("policyTermId", termId.Value.ToString());
            entryId = ledger.Post(new EntrySpec(EntryTypes.TermMoved, sourceId, legs, lineage, attachOnly ? "bil.BillingAccount.attachTerm" : "bil.BillingAccount.moveTerm"));
        }

        plan.BillingAccountId = targetId;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return DomainError.Of(ModuleCode.BIL, "STALE", "The term changed meanwhile; reload and retry.");
        }

        var invoicesMoved = 0;
        if (movesBalances)
        {
            invoicesMoved = await db.Database.SqlQuery<int>($"SELECT bil.repoint_term_invoices({termId.Value}, {sourceId.Value}, {targetId.Value}) AS \"Value\"")
                .SingleAsync(cancellationToken).ConfigureAwait(false);
        }

        return Outcome(termId, sourceId, targetId, moved: true, invoicesMoved, balances, entryId);
    }

    /// <summary>The refusal when the term has activity a move cannot carry over (allocations, credit applications, write-offs, submitted debits, other ledger balances).</summary>
    private static async Task<DomainError?> BlockerAsync(
        BillingDbContext db, PolicyTermId termId, List<InvoiceId> invoices, Dictionary<string, decimal> net, CancellationToken cancellationToken)
    {
        var allocated = await db.Allocations.AsNoTracking().Where(a => a.TermId == termId).SumAsync(a => (decimal?)a.Amount, cancellationToken).ConfigureAwait(false);
        if (allocated is > 0m)
        {
            return DomainError.Of(ModuleCode.BIL, "HAS-ALLOCATIONS", "Receipts are allocated to this term; unallocate them first (bil.Allocation.unallocate), then move the term.");
        }

        if (await db.CreditApplications.AsNoTracking().AnyAsync(
                c => invoices.Contains(c.CreditNoteId) || (c.TargetInvoiceId != null && invoices.Contains(c.TargetInvoiceId.Value)), cancellationToken).ConfigureAwait(false))
        {
            // TODO(hardening): move credit applications with the term.
            return AccountRules.NotEligible("Credit notes of this term are applied or refunded; the term cannot move.");
        }

        if (await db.WriteOffs.AsNoTracking().AnyAsync(w => invoices.Contains(w.InvoiceId), cancellationToken).ConfigureAwait(false))
        {
            // TODO(hardening): move write-offs with the term.
            return AccountRules.NotEligible("An invoice of this term has a write-off; the term cannot move.");
        }

        if (await db.DirectDebitItems.AsNoTracking().AnyAsync(d => invoices.Contains(d.InvoiceId) && d.State == DirectDebitStates.Submitted, cancellationToken).ConfigureAwait(false))
        {
            return AccountRules.NotEligible("A direct debit of this term is at the bank; wait for its answer before moving the term.");
        }

        if (net.Any(n => n.Value != 0m && !TermMoveSql.MovableAccounts.Contains(n.Key, StringComparer.Ordinal)))
        {
            return AccountRules.NotEligible("The term has a balance on a ledger account that does not move between accounts (unapplied cash, refunds payable or a clearing).");
        }

        return null;
    }

    private static LineDimensions Dimensions(BillingAccountId account, PlanInstanceRow plan) =>
        new() { BillingAccountId = account, PolicyId = plan.PolicyId, PolicyTermId = plan.TermId };

    private static BillingAccountTermMoveResult Outcome(
        PolicyTermId term, BillingAccountId source, BillingAccountId target, bool moved, int invoices, List<TermMovedBalance> balances, Guid? entryId) => new()
    {
        TermId = term,
        SourceBillingAccountId = source.Value,
        TargetBillingAccountId = target.Value,
        Moved = moved,
        InvoicesMoved = invoices,
        Balances = balances,
        LedgerEntryId = entryId,
    };
}

internal sealed class AttachTermToAccountHandler(BillingDbContext db, LedgerWriter ledger) : ICommandHandler<AttachTermToAccount, BillingAccountTermMoveResult>
{
    public Task<Result<BillingAccountTermMoveResult>> HandleAsync(AttachTermToAccount command, CancellationToken cancellationToken) =>
        TermMover.RunAsync(db, ledger, command.Request.TermId, command.Request.TargetBillingAccountId, attachOnly: true, leaveBilled: false, cancellationToken);
}

internal sealed class MoveTermHandler(BillingDbContext db, LedgerWriter ledger) : ICommandHandler<MoveTerm, BillingAccountTermMoveResult>
{
    public Task<Result<BillingAccountTermMoveResult>> HandleAsync(MoveTerm command, CancellationToken cancellationToken) =>
        TermMover.RunAsync(
            db, ledger, command.Request.TermId, command.Request.TargetBillingAccountId, attachOnly: false,
            leaveBilled: command.Request.BilledItems == BillingAccountMoveTermRequest.BilledItemsValue.LeaveOnSource, cancellationToken);
}

/// <summary>Audit facts of the term moves: the term and both accounts; no personal data.</summary>
internal sealed class TermMoveAuditor<TCommand> : ICommandAuditor<TCommand, BillingAccountTermMoveResult>
    where TCommand : ICommand<BillingAccountTermMoveResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<BillingAccountTermMoveResult>? result)
    {
        var (term, target, reason) = command switch
        {
            AttachTermToAccount c => (c.Request.TermId.Value, c.Request.TargetBillingAccountId, c.Request.Reason),
            MoveTerm c => (c.Request.TermId.Value, c.Request.TargetBillingAccountId, c.Request.Reason),
            _ => (Guid.Empty, Guid.Empty, null),
        };
        var account = result is { IsSuccess: true } ok ? ok.Value.SourceBillingAccountId : target;
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, "BillingAccount", account.ToString("D")),
            BusinessKeys = BusinessKeys.Empty.With("billingAccountId", account.ToString("D")).With("targetBillingAccountId", target.ToString("D")).With("policyTermId", term.ToString("D")),
            Changes = result is { IsSuccess: true } done
                ? AuditDiff.Compute(null, new { operation = typeof(TCommand).Name, reason, moved = done.Value.Moved, invoices = done.Value.InvoicesMoved, ledgerEntryId = done.Value.LedgerEntryId })
                : [],
        };
    }
}
