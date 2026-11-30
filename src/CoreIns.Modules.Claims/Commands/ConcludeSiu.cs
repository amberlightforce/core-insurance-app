using System.Text.Json;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Contracts.Events;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Outcome = CoreIns.Modules.Claims.Contracts.Api.SiuConcludeRequest.OutcomeValue;

namespace CoreIns.Modules.Claims.Commands;

/// <summary><c>clm.Siu.conclude</c> (BO-CLM-11 follow-up).</summary>
internal sealed record ConcludeSiu(SiuConcludeRequest Request) : ICommand<SiuConcludeResponse>;

/// <summary>Shape rules.</summary>
internal sealed class ConcludeSiuValidator : AbstractValidator<ConcludeSiu>
{
    public ConcludeSiuValidator()
    {
        RuleFor(c => c.Request.ClaimId).NotNull();
        RuleFor(c => c.Request.ExpectedRecordVersion).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(2000);
    }
}

/// <summary>
/// Concludes the open SIU case of a claim. NO_FRAUD and INCONCLUSIVE release the payment hold (case status RELEASED) and move the claim
/// from UnderInvestigation back to InProgress; FRAUD_CONFIRMED closes the case as CONFIRMED but keeps both the hold and the
/// UnderInvestigation sub-status (the claim model has no fraud state; the handler then closes or denies the claim by the normal routes).
/// The outcome, concluder, time and the encrypted reason are recorded on the case row, the WRK task of the case completes (best effort) and
/// <c>SiuCaseConcluded</c> carries the case id and outcome code only. Maker-checker: the concluder must not be the actor who triggered the
/// score that opened the case (CLM-ERR-SOD). A second conclusion finds no open case (CLM-ERR-SIU-NOT-OPEN).
/// The WRK task is completed best effort: WRK lets only the assignee close an activity and CLM has no take/assign operation, so a concluder who has not
/// taken the task leaves it open (logged). TODO(hardening): WRK should close the task on SiuCaseConcluded.
/// TODO(hardening): a four-eyes approval of FRAUD_CONFIRMED, a fraud-confirmed claim state and a re-open of a concluded case.
/// </summary>
internal sealed partial class ConcludeSiuHandler(
    ClaimsDbContext db,
    RequestContext context,
    IClock clock,
    IEventPublisher events,
    ClaimProtection protection,
    IServiceProvider services,
    ILogger<ConcludeSiuHandler> logger) : ICommandHandler<ConcludeSiu, SiuConcludeResponse>
{
    public async Task<Result<SiuConcludeResponse>> HandleAsync(ConcludeSiu command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var legalEntity = protection.Current(context);
        var claim = await ClaimSupport.LoadAsync(db, legalEntity, request.ClaimId, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return ClaimSupport.NotFound("claim");
        }

        var row = await db.FraudScores
            .Where(f => f.LegalEntityId == legalEntity && f.ClaimId == claim.ClaimId && f.SiuCaseId == request.SiuCaseId)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ClaimSupport.NotFound("SIU case");
        }

        if (row.SiuStatus != FraudScoreRow.SiuOpen)
        {
            return DomainError.Of(ModuleCode.CLM, "SIU-NOT-OPEN", "The SIU case is already concluded.");
        }

        if (claim.RecordVersion != request.ExpectedRecordVersion)
        {
            return ClaimSupport.Stale(claim.RecordVersion);
        }

        var actor = context.Actor.ToString();
        if (string.Equals(row.CreatedBy, actor, StringComparison.Ordinal))
        {
            return DomainError.Of(ModuleCode.CLM, "SOD", "The SIU case cannot be concluded by the actor who triggered the fraud score.");
        }

        var confirmed = request.Outcome == Outcome.FraudConfirmed;
        var now = clock.Now;
        if (!confirmed && claim.Status == ClaimStates.Open && claim.SubStatus == Codes.Of(ClaimState.UnderInvestigation))
        {
            var moved = ClaimStateModel.Fire(ClaimStates.FromColumns(claim.Status, claim.SubStatus), ClaimTrigger.HandlerAction);
            if (moved.IsFailure)
            {
                return moved.Error!;
            }

            (claim.Status, claim.SubStatus) = ClaimStates.ToColumns(moved.Value);
            claim.UpdatedAt = now;
            claim.RecordVersion++;
        }

        var outcomeCode = request.Outcome switch { Outcome.NoFraud => "NO_FRAUD", Outcome.Inconclusive => "INCONCLUSIVE", _ => "FRAUD_CONFIRMED" };
        row.SiuStatus = confirmed ? FraudScoreRow.SiuConfirmed : FraudScoreRow.SiuReleased;
        row.SiuOutcome = outcomeCode;
        row.ConcludedAt = now;
        row.ConcludedBy = actor;
        row.ConclusionReasonEncrypted = await protection.EncryptAsync(
            legalEntity, ClaimProtection.SiuConclusionField, row.ScoreId, request.Reason.Trim(), cancellationToken).ConfigureAwait(false);
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ClaimSupport.Stale();
        }

        events.Publish(new OutgoingEvent(
            EventDescriptor.From(SiuCaseConcludedV1.Descriptor), ClaimEvents.AggregateType, claim.ClaimId.Value.ToString(),
            new SiuCaseConcludedV1 { CaseId = request.SiuCaseId, OutcomeCode = outcomeCode },
            BusinessKeys.Empty.With("claimId", claim.ClaimId.Value.ToString())));

        await CompleteTaskAsync(row, outcomeCode, cancellationToken).ConfigureAwait(false);
        return new SiuConcludeResponse
        {
            ClaimId = claim.ClaimId,
            SiuCaseId = request.SiuCaseId,
            Outcome = Map(request.Outcome),
            SiuHold = confirmed,
            ClaimSubStatus = claim.SubStatus ?? string.Empty,
            RecordVersion = claim.RecordVersion,
            ConcludedAt = now,
        };
    }

    private static SiuConcludeResponse.OutcomeValue Map(Outcome outcome) => outcome switch
    {
        Outcome.NoFraud => SiuConcludeResponse.OutcomeValue.NoFraud,
        Outcome.Inconclusive => SiuConcludeResponse.OutcomeValue.Inconclusive,
        _ => SiuConcludeResponse.OutcomeValue.FraudConfirmed,
    };

    private async Task CompleteTaskAsync(FraudScoreRow row, string outcomeCode, CancellationToken cancellationToken)
    {
        if (row.SiuActivityId is not { } activity || services.GetService(typeof(IWorkActivityService)) is not IWorkActivityService work)
        {
            return;
        }

        try
        {
            await work.CompleteAsync(
                new ActivityCompleteRequest { Id = activity, Outcome = JsonSerializer.SerializeToElement(outcomeCode) },
                new CommandOptions(IdempotencyKey.From(row.SiuCaseId!.Value)),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            LogFailed(logger, ex, row.SiuCaseId!.Value, outcomeCode);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The work task of SIU case {CaseId} could not be completed (outcome {Outcome}).")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid caseId, string outcome);
}

/// <summary>Audit facts of <c>clm.Siu.conclude</c>: ids and outcome; the reason text is not audited.</summary>
internal sealed class ConcludeSiuAuditor : ICommandAuditor<ConcludeSiu, SiuConcludeResponse>
{
    public CommandAuditFacts Describe(ConcludeSiu command, Result<SiuConcludeResponse>? result)
    {
        var facts = new CommandAuditFacts
        {
            ObjectRef = ObjectRef.For(ModuleCode.CLM, "Claim", command.Request.ClaimId),
            BusinessKeys = BusinessKeys.Empty.With("claimId", command.Request.ClaimId.Value.ToString()),
        };
        return result is not { IsSuccess: true } success
            ? facts
            : facts with
            {
                Changes = AuditDiff.Compute(
                    new { siuStatus = "OPEN" },
                    new { siuStatus = success.Value.SiuHold ? "CONFIRMED" : "RELEASED", outcome = success.Value.Outcome.ToString(), subStatus = success.Value.ClaimSubStatus }),
            };
    }
}
