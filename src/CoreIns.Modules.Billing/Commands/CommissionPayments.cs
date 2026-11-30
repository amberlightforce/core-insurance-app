using System.Globalization;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Queries;
using CoreIns.Modules.Billing.Services;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.Rules;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Billing.Commands;

/// <summary><c>bil.Commission.approve</c> (BO-BIL-17): a second person approves a calculated statement for payment.</summary>
internal sealed record ApproveCommission(CommissionApproveRequest Request) : ICommand<CommissionApproveResponse>;

internal sealed class ApproveCommissionValidator : AbstractValidator<ApproveCommission>
{
    public ApproveCommissionValidator() => RuleFor(c => c.Request.StatementId).NotEmpty();
}

/// <summary>
/// Maker is never checker (D-SL3-14, pitfall 5): whoever calculated a line of the statement cannot approve it. Approving an approved statement again
/// returns it unchanged. A new calculation line sets the statement back to CALCULATED (see <see cref="CommissionService.StoreAsync"/>).
/// TODO(hardening): the approval is in-module (maker/checker by actor); a PLT approval request with subject and content hash would add authority limits and an inbox.
/// </summary>
internal sealed class ApproveCommissionHandler(BillingDbContext db, LedgerWriter ledger, RequestContext context, IClock clock) : ICommandHandler<ApproveCommission, CommissionApproveResponse>
{
    public const string ObjectType = "CommissionStatement";

    public async Task<Result<CommissionApproveResponse>> HandleAsync(ApproveCommission command, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        var id = command.Request.StatementId;
        var lockKey = "bil.commission-pay:" + id.ToString("D");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
        var statement = await db.CommissionStatements.FirstOrDefaultAsync(s => s.LegalEntityId == legalEntity && s.StatementId == id, cancellationToken).ConfigureAwait(false);
        if (statement is null)
        {
            return BillingErrors.NotFound("commission statement");
        }

        if (statement.State == CommissionStatementStates.Approved)
        {
            return new CommissionApproveResponse { Statement = CommissionService.Map(statement) };
        }

        if (statement.Commission <= 0m)
        {
            return DomainError.Of(ModuleCode.BIL, "COMMISSION-NOTHING-TO-APPROVE", "The statement has no positive commission to pay.");
        }

        var actor = context.Actor.ToString();
        if (await db.CommissionLines.AsNoTracking().AnyAsync(l => l.StatementId == id && l.CalculatedBy == actor, cancellationToken).ConfigureAwait(false))
        {
            return DomainError.Of(ModuleCode.BIL, "COMMISSION-SELF-APPROVAL", "The approver calculated lines of this statement; a second person must approve it.");
        }

        statement.State = CommissionStatementStates.Approved;
        statement.ApprovedBy = actor;
        statement.ApprovedAt = clock.Now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CommissionApproveResponse { Statement = CommissionService.Map(statement) };
    }
}

internal sealed class ApproveCommissionAuditor : ICommandAuditor<ApproveCommission, CommissionApproveResponse>
{
    public CommandAuditFacts Describe(ApproveCommission command, Result<CommissionApproveResponse>? result)
    {
        var id = command.Request.StatementId.ToString("D");
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, ApproveCommissionHandler.ObjectType, id),
            BusinessKeys = BusinessKeys.Empty.With("statementId", id),
            Changes = result is { IsSuccess: true } ok ? AuditDiff.Compute(null, new { State = ok.Value.Statement.State.ToString(), Commission = ok.Value.Statement.Commission.Amount.ToString(CultureInfo.InvariantCulture) }) : [],
        };
    }
}

/// <summary><c>bil.Commission.runPayments</c> (BO-BIL-17): pays the approved commission of an intermediary month.</summary>
internal sealed record RunCommissionPayments(CommissionRunPaymentsRequest Request) : ICommand<CommissionRunPaymentsResponse>;

internal sealed class RunCommissionPaymentsValidator : AbstractValidator<RunCommissionPayments>
{
    public RunCommissionPaymentsValidator()
    {
        RuleFor(c => c.Request.ProducerCode).NotEmpty().MaximumLength(128);
        RuleFor(c => c.Request.Period).Must(p => StatementRef.IsPeriod(p)).WithMessage("The period must be yyyy-MM.");
        RuleFor(c => c.Request.Currency).Length(3);
        RuleFor(c => c.Request.PayeeAccountId).NotEmpty();
    }
}

/// <summary>
/// Pays the commission of an APPROVED statement. The payable lines are those not paid by an earlier run and not held by a dispute (a held line is
/// never paid). The gross is netted against what the intermediary still owes on the account current (a positive balance, less the set-off of earlier runs):
/// net = gross - set-off. A net that is not positive is skipped (ZERO_NET: nothing is requested, the lines stay unpaid); a positive net is requested as
/// one <c>BIL_COMMISSION</c> disbursement through the shared service (authority of the requester, second approver and batch release are BO-BIL-09/10), and
/// the lines are marked paid in the same transaction (the line is the key, so a repeat run finds nothing left: NOTHING_PAYABLE).
/// TODO(hardening): the set-off is recorded on the payment but not yet posted to the account-current ledger; no FIN accounting rows for the accrual or the set-off;
/// a rejected or returned disbursement does not reopen its lines; the payee party and account come from the request (a registry of intermediary payees belongs to PTY).
/// </summary>
internal sealed class RunCommissionPaymentsHandler(
    BillingDbContext db, AccountCurrentReader accounts, LedgerWriter ledger, RequestContext context, IClock clock, IServiceProvider services)
    : ICommandHandler<RunCommissionPayments, CommissionRunPaymentsResponse>
{
    public const string ObjectType = "CommissionPayment";

    public async Task<Result<CommissionRunPaymentsResponse>> HandleAsync(RunCommissionPayments command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (!CommissionService.ValidInput(r.ProducerCode, r.Period, r.Currency))
        {
            return CommissionService.InputError();
        }

        var legalEntity = ledger.LegalEntityId;
        var currency = Currency.FromCode(r.Currency);
        var lockKey = "bil.commission:" + r.ProducerCode + ":" + r.Period + ":" + r.Currency;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
        var statement = await db.CommissionStatements.FirstOrDefaultAsync(
            s => s.LegalEntityId == legalEntity && s.ProducerCode == r.ProducerCode && s.Period == r.Period && s.Currency == r.Currency, cancellationToken).ConfigureAwait(false);
        if (statement is null)
        {
            return BillingErrors.NotFound("commission statement");
        }

        if (statement.State != CommissionStatementStates.Approved)
        {
            return DomainError.Of(ModuleCode.BIL, "COMMISSION-NOT-APPROVED", "The commission statement is not approved; a second person must approve it before it is paid.");
        }

        var lines = await db.CommissionLines.AsNoTracking().Where(l => l.StatementId == statement.StatementId).OrderBy(l => l.LineId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = lines.Select(l => l.LineId).ToList();
        var paid = (await db.CommissionPaymentLines.AsNoTracking().Where(p => ids.Contains(p.LineId)).Select(p => p.LineId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var disputed = (await db.CommissionDisputeLines.AsNoTracking().Where(d => ids.Contains(d.LineId)).Select(d => d.LineId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var unpaid = lines.Where(l => !paid.Contains(l.LineId)).ToList();
        var held = unpaid.Where(l => disputed.Contains(l.LineId)).Select(l => l.LineId).ToList();
        var payable = unpaid.Where(l => !disputed.Contains(l.LineId)).ToList();
        var gross = Round(payable.Sum(l => l.Commission));

        CommissionRunPaymentsResponse Skipped(CommissionRunPaymentsResponse.OutcomeValue outcome, decimal offset) => new()
        {
            Outcome = outcome,
            Statement = CommissionService.Map(statement),
            PaidLines = [],
            HeldLines = held,
            Gross = new Money(gross, currency),
            Offset = new Money(offset, currency),
            Net = new Money(Round(gross - offset), currency),
        };

        if (payable.Count == 0)
        {
            return Skipped(CommissionRunPaymentsResponse.OutcomeValue.NothingPayable, 0m);
        }

        // Netting against the account current: what the intermediary still owes (balance = billed - commission - collected), less the set-off of earlier runs.
        var loaded = await accounts.LoadAsync(new StatementRef(null, r.ProducerCode, r.Period, r.Currency), cancellationToken).ConfigureAwait(false);
        var balance = loaded is null ? 0m : loaded.Data.PremiumBilled - loaded.Data.Commission - loaded.Data.Collected;
        var earlierOffset = await db.CommissionPayments.AsNoTracking().Where(p => p.StatementId == statement.StatementId).Select(p => p.Offset).ToListAsync(cancellationToken).ConfigureAwait(false);
        var owed = Math.Max(0m, Math.Max(0m, balance) - earlierOffset.Sum());
        var offset = Round(Math.Min(Math.Max(gross, 0m), owed));
        var net = Round(gross - offset);
        if (gross <= 0m || net <= 0m)
        {
            return Skipped(CommissionRunPaymentsResponse.OutcomeValue.ZeroNet, offset);
        }

        var paymentId = Guid.CreateVersion7();
        var sequence = await db.CommissionPayments.AsNoTracking().CountAsync(p => p.StatementId == statement.StatementId, cancellationToken).ConfigureAwait(false) + 1;
        DisbursementRequestResponse disbursement;
        try
        {
            disbursement = await services.GetRequiredService<IBillingDisbursementService>().RequestAsync(
                new DisbursementRequestRequest
                {
                    SourceType = DisbursementCodes.CommissionPayment,
                    SourceId = paymentId.ToString("D"),
                    PayeePartyId = r.PayeePartyId,
                    PayeeAccountId = r.PayeeAccountId,
                    Amount = new Money(net, currency),
                    Method = DisbursementCodes.SepaCreditTransfer,
                    StatementReference = $"COMMISSION {r.Period} {statement.StatementId:N}-{sequence}",
                    PurposeText = "Commission payment",
                },
                CommandOptions.New(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        var now = clock.Now;
        var payment = new CommissionPaymentRow
        {
            CommissionPaymentId = paymentId, LegalEntityId = legalEntity, StatementId = statement.StatementId, DisbursementId = disbursement.DisbursementId.Value,
            DisbursementNumber = disbursement.DisbursementNumber?.Value, Currency = r.Currency, Gross = gross, Offset = offset, Net = net, LineCount = payable.Count,
            CreatedBy = context.Actor.ToString(), CreatedAt = now,
        };
        db.CommissionPayments.Add(payment);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var line in payable)
        {
            db.CommissionPaymentLines.Add(new CommissionPaymentLineRow { LineId = line.LineId, CommissionPaymentId = paymentId, LegalEntityId = legalEntity });
        }

        statement.Paid += gross;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CommissionRunPaymentsResponse
        {
            Outcome = CommissionRunPaymentsResponse.OutcomeValue.Paid,
            Statement = CommissionService.Map(statement),
            Payment = new CommissionPayment
            {
                CommissionPaymentId = paymentId,
                StatementId = statement.StatementId,
                DisbursementId = disbursement.DisbursementId,
                DisbursementNumber = disbursement.DisbursementNumber,
                Gross = new Money(gross, currency),
                Offset = new Money(offset, currency),
                Net = new Money(net, currency),
                LineCount = payable.Count,
                PaidAt = now,
            },
            PaidLines = [.. payable.Select(l => l.LineId)],
            HeldLines = held,
            Gross = new Money(gross, currency),
            Offset = new Money(offset, currency),
            Net = new Money(net, currency),
        };
    }

    private static decimal Round(decimal value) => DecimalRounding.RoundTo(value, 2, DecimalRounding.DefaultMoneyMode);
}

internal sealed class RunCommissionPaymentsAuditor : ICommandAuditor<RunCommissionPayments, CommissionRunPaymentsResponse>
{
    public CommandAuditFacts Describe(RunCommissionPayments command, Result<CommissionRunPaymentsResponse>? result)
    {
        var key = command.Request.ProducerCode + "~" + command.Request.Period + "~" + command.Request.Currency;
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, RunCommissionPaymentsHandler.ObjectType, key),
            BusinessKeys = BusinessKeys.Empty.With("producerCode", command.Request.ProducerCode).With("period", command.Request.Period),
            Changes = result is { IsSuccess: true } ok
                ? AuditDiff.Compute(null, new { Outcome = ok.Value.Outcome.ToString(), Gross = ok.Value.Gross.Amount.ToString(CultureInfo.InvariantCulture), Offset = ok.Value.Offset.Amount.ToString(CultureInfo.InvariantCulture), Net = ok.Value.Net.Amount.ToString(CultureInfo.InvariantCulture), Paid = ok.Value.PaidLines.Count })
                : [],
        };
    }
}
