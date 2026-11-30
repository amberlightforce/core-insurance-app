using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Queries;
using CoreIns.Modules.Billing.Services;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CoreIns.Modules.Billing.Commands;

/// <summary><c>bil.AccountCurrent.dispute</c> (BO-BIL-15b): the intermediary disputes items of a statement; the items are held and a review task opens in the Work queue.</summary>
internal sealed record DisputeAccountCurrent(AccountCurrentDisputeRequest Request) : ICommand<AccountCurrentDisputeResponse>;

internal sealed class DisputeAccountCurrentValidator : AbstractValidator<DisputeAccountCurrent>
{
    public DisputeAccountCurrentValidator()
    {
        RuleFor(c => c.Request.StatementId).NotEmpty().MaximumLength(200);
        RuleFor(c => c.Request.ItemIds).NotEmpty().Must(i => i.Count <= 500).WithMessage("A dispute holds at most 500 items.");
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(1000);
    }
}

internal sealed partial class DisputeAccountCurrentHandler(
    BillingDbContext db, AccountCurrentReader reader, LedgerWriter ledger, RequestContext context, IClock clock, IServiceProvider services, ILogger<DisputeAccountCurrentHandler> logger)
    : ICommandHandler<DisputeAccountCurrent, AccountCurrentDisputeResponse>
{
    public const string ObjectType = "AccountCurrentDispute";

    public async Task<Result<AccountCurrentDisputeResponse>> HandleAsync(DisputeAccountCurrent command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (!StatementRef.TryParse(r.StatementId, out var reference))
        {
            return DomainError.Of(ModuleCode.BIL, "STATEMENT-ID", "The statement id is neither a statement id nor producerCode~yyyy-MM~CUR.");
        }

        var loaded = await reader.LoadAsync(reference, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return BillingErrors.NotFound("statement");
        }

        var itemIds = r.ItemIds.Distinct().ToList();
        var known = loaded.Items.Select(i => i.ItemId).ToHashSet();
        if (itemIds.Any(i => !known.Contains(i)))
        {
            return DomainError.Of(ModuleCode.BIL, "ITEM-NOT-FOUND", "An item id is not an item of the statement.");
        }

        var legalEntity = ledger.LegalEntityId;
        var lockKey = "bil.account-current-dispute:" + legalEntity.Value.ToString("D") + ":" + loaded.Data.ProducerCode + ":" + loaded.Data.Period;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
        if (await db.AccountCurrentDisputeItems.AsNoTracking().AnyAsync(d => itemIds.Contains(d.ItemId), cancellationToken).ConfigureAwait(false))
        {
            return DomainError.Of(ModuleCode.BIL, "ALREADY-DISPUTED", "An item is held by an open dispute already.");
        }

        var dispute = new AccountCurrentDisputeRow
        {
            DisputeId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            StatementRef = loaded.Id,
            ProducerCode = loaded.Data.ProducerCode,
            Period = loaded.Data.Period,
            Currency = loaded.Data.Currency,
            Reason = r.Reason.Trim(),
            State = AccountCurrentDisputeStates.Open,
            OpenedBy = context.Actor.ToString(),
            OpenedAt = clock.Now,
        };
        db.AccountCurrentDisputes.Add(dispute);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var item in itemIds)
        {
            db.AccountCurrentDisputeItems.Add(new AccountCurrentDisputeItemRow { DisputeId = dispute.DisputeId, ItemId = item, LegalEntityId = legalEntity });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        dispute.WorkActivityId = await RaiseTaskAsync(dispute, cancellationToken).ConfigureAwait(false);
        if (dispute.WorkActivityId is not null)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new AccountCurrentDisputeResponse
        {
            Dispute = new AccountCurrentDispute
            {
                DisputeId = dispute.DisputeId,
                StatementId = dispute.StatementRef,
                ProducerCode = dispute.ProducerCode,
                Period = dispute.Period,
                Reason = dispute.Reason,
                State = AccountCurrentDispute.StateValue.Open,
                WorkActivityId = dispute.WorkActivityId,
                OpenedBy = dispute.OpenedBy,
                OpenedAt = dispute.OpenedAt,
            },
            HeldItems = itemIds,
        };
    }

    /// <summary>
    /// The review task (<c>wrk.Activity.create</c>, idempotent on the dispute). A missing or failing Work service never blocks the dispute: the items are held
    /// and the dispute row is the system of record. TODO(hardening): retry a failed raise from a sweeper.
    /// </summary>
    private async Task<Guid?> RaiseTaskAsync(AccountCurrentDisputeRow dispute, CancellationToken cancellationToken)
    {
        var work = services.GetService<IWorkActivityService>();
        if (work is null)
        {
            LogUnavailable(logger);
            return null;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{AccountCurrentWork.Pattern}|{dispute.DisputeId:D}"));
        try
        {
            var created = await work.CreateAsync(
                new ActivityCreateRequest
                {
                    PatternCode = AccountCurrentWork.Pattern,
                    PrimaryObject = new ObjectRef(ModuleCode.BIL, ObjectType, dispute.DisputeId.ToString("D")),
                    RaisingModule = ModuleCode.BIL,
                    CauseRef = $"{dispute.ProducerCode}:{dispute.Period}",
                },
                new CommandOptions(IdempotencyKey.From(new Guid(hash.AsSpan(0, 16)))),
                cancellationToken).ConfigureAwait(false);
            return created.ActivityId.Value;
        }
#pragma warning disable CA1031 // The dispute is recorded; the missing task is logged.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Work service is not available; the account-current dispute task was not raised.")]
    private static partial void LogUnavailable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Raising the account-current dispute task failed; the dispute stands.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>The Work pattern of an account-current dispute (seeded by the WRK migration SeedAccountCurrentPattern).</summary>
internal static class AccountCurrentWork
{
    public const string Pattern = "WRK-BIL-ACCOUNT-CURRENT-DISPUTE";
}

internal sealed class DisputeAccountCurrentAuditor : ICommandAuditor<DisputeAccountCurrent, AccountCurrentDisputeResponse>
{
    public CommandAuditFacts Describe(DisputeAccountCurrent command, Result<AccountCurrentDisputeResponse>? result)
    {
        var dispute = result is { IsSuccess: true } ok ? ok.Value.Dispute : null;
        var id = dispute?.DisputeId.ToString("D") ?? "new";
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, DisputeAccountCurrentHandler.ObjectType, id),
            BusinessKeys = BusinessKeys.Empty.With("disputeId", id),
            Changes = dispute is null ? [] : AuditDiff.Compute(null, new { dispute.ProducerCode, dispute.Period, Items = command.Request.ItemIds.Count }),
        };
    }
}
