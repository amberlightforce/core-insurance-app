using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Queries;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Services;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.Commands;

/// <summary><c>bil.Commission.calculate</c> (BO-BIL-16): calculates the commission of the collected items of an intermediary for a month and stores the lines and statements.</summary>
internal sealed record CalculateCommission(CommissionCalculateRequest Request) : ICommand<CommissionCalculateResponse>;

internal sealed class CalculateCommissionValidator : AbstractValidator<CalculateCommission>
{
    public CalculateCommissionValidator()
    {
        RuleFor(c => c.Request.ProducerCode).NotEmpty().MaximumLength(128);
        RuleFor(c => c.Request.Period).Must(p => StatementRef.IsPeriod(p)).WithMessage("The period must be yyyy-MM.");
        RuleFor(c => c.Request.Currency).Length(3);
    }
}

internal sealed class CalculateCommissionHandler(BillingDbContext db, CommissionService service) : ICommandHandler<CalculateCommission, CommissionCalculateResponse>
{
    public const string ObjectType = "CommissionStatement";

    public async Task<Result<CommissionCalculateResponse>> HandleAsync(CalculateCommission command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (!CommissionService.ValidInput(r.ProducerCode, r.Period, r.Currency))
        {
            return CommissionService.InputError();
        }

        var lockKey = "bil.commission:" + r.ProducerCode + ":" + r.Period + ":" + r.Currency;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
        var plan = await service.PlanAsync(r.ProducerCode, r.Period, r.Currency, onlyNew: true, draftRatePct: null, cancellationToken).ConfigureAwait(false);
        if (plan.IsFailure)
        {
            return plan.Error!;
        }

        var (statements, added) = await service.StoreAsync(plan.Value, cancellationToken).ConfigureAwait(false);
        return new CommissionCalculateResponse
        {
            Statements = [.. statements.Select(CommissionService.Map)],
            AddedLines = [.. added.Select(l => CommissionService.MapLine(l, false))],
            Skipped = plan.Value.Skipped,
        };
    }
}

internal sealed class CalculateCommissionAuditor : ICommandAuditor<CalculateCommission, CommissionCalculateResponse>
{
    public CommandAuditFacts Describe(CalculateCommission command, Result<CommissionCalculateResponse>? result)
    {
        var key = command.Request.ProducerCode + "~" + command.Request.Period + "~" + command.Request.Currency;
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, CalculateCommissionHandler.ObjectType, key),
            BusinessKeys = BusinessKeys.Empty.With("producerCode", command.Request.ProducerCode).With("period", command.Request.Period),
            Changes = result is { IsSuccess: true } ok ? AuditDiff.Compute(null, new { Added = ok.Value.AddedLines.Count, Skipped = ok.Value.Skipped.Count }) : [],
        };
    }
}

/// <summary><c>bil.Commission.dispute</c> (BO-BIL-16): the intermediary disputes commission lines of a statement; the lines are held.</summary>
internal sealed record DisputeCommission(CommissionDisputeRequest Request) : ICommand<CommissionDisputeResponse>;

internal sealed class DisputeCommissionValidator : AbstractValidator<DisputeCommission>
{
    public DisputeCommissionValidator()
    {
        RuleFor(c => c.Request.StatementId).NotEmpty();
        RuleFor(c => c.Request.LineIds).NotEmpty().Must(i => i.Count <= 500).WithMessage("A dispute holds at most 500 lines.");
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(1000);
    }
}

internal sealed class DisputeCommissionHandler(BillingDbContext db, Services.LedgerWriter ledger, RequestContext context, IClock clock) : ICommandHandler<DisputeCommission, CommissionDisputeResponse>
{
    public const string ObjectType = "CommissionDispute";

    public async Task<Result<CommissionDisputeResponse>> HandleAsync(DisputeCommission command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var legalEntity = ledger.LegalEntityId;
        var statement = await db.CommissionStatements.AsNoTracking().FirstOrDefaultAsync(s => s.LegalEntityId == legalEntity && s.StatementId == r.StatementId, cancellationToken).ConfigureAwait(false);
        if (statement is null)
        {
            return BillingErrors.NotFound("commission statement");
        }

        var lineIds = r.LineIds.Distinct().ToList();
        var known = await db.CommissionLines.AsNoTracking().Where(l => l.StatementId == statement.StatementId && lineIds.Contains(l.LineId)).Select(l => l.LineId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (known.Count != lineIds.Count)
        {
            return DomainError.Of(ModuleCode.BIL, "COMMISSION-LINE-NOT-FOUND", "A line id is not a line of the statement.");
        }

        var lockKey = "bil.commission-dispute:" + statement.StatementId.ToString("D");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
        if (await db.CommissionDisputeLines.AsNoTracking().AnyAsync(d => lineIds.Contains(d.LineId), cancellationToken).ConfigureAwait(false))
        {
            return DomainError.Of(ModuleCode.BIL, "COMMISSION-ALREADY-DISPUTED", "A line is held by an open dispute already.");
        }

        var dispute = new CommissionDisputeRow
        {
            DisputeId = Guid.CreateVersion7(), LegalEntityId = legalEntity, StatementId = statement.StatementId, Reason = r.Reason.Trim(),
            OpenedBy = context.Actor.ToString(), OpenedAt = clock.Now,
        };
        db.CommissionDisputes.Add(dispute);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in lineIds)
        {
            db.CommissionDisputeLines.Add(new CommissionDisputeLineRow { DisputeId = dispute.DisputeId, LineId = id, LegalEntityId = legalEntity });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CommissionDisputeResponse
        {
            Dispute = new CommissionDispute
            {
                DisputeId = dispute.DisputeId, StatementId = dispute.StatementId, Reason = dispute.Reason, State = CommissionDispute.StateValue.Open,
                OpenedBy = dispute.OpenedBy, OpenedAt = dispute.OpenedAt,
            },
            HeldLines = lineIds,
        };
    }
}

internal sealed class DisputeCommissionAuditor : ICommandAuditor<DisputeCommission, CommissionDisputeResponse>
{
    public CommandAuditFacts Describe(DisputeCommission command, Result<CommissionDisputeResponse>? result)
    {
        var dispute = result is { IsSuccess: true } ok ? ok.Value.Dispute : null;
        var id = dispute?.DisputeId.ToString("D") ?? "new";
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, DisputeCommissionHandler.ObjectType, id),
            BusinessKeys = BusinessKeys.Empty.With("disputeId", id),
            Changes = dispute is null ? [] : AuditDiff.Compute(null, new { Statement = dispute.StatementId, Lines = command.Request.LineIds.Count }),
        };
    }
}
