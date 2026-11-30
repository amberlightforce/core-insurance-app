using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Contracts.Events;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Claims.Services.Fraud;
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

namespace CoreIns.Modules.Claims.Commands;

/// <summary><c>clm.Fraud.score</c> (BO-CLM-11, REQ-CLM-201..209).</summary>
internal sealed record ScoreFraud(FraudScoreRequest Request) : ICommand<FraudScoreResponse>;

/// <summary>Shape rules.</summary>
internal sealed class ScoreFraudValidator : AbstractValidator<ScoreFraud>
{
    public ScoreFraudValidator() => RuleFor(c => c.Request.ClaimId).NotNull();
}

/// <summary>
/// The SIU payment hold (BO-CLM-11): an open SIU case, or one concluded FRAUD_CONFIRMED, holds every new payment set of the claim;
/// <c>clm.Siu.conclude</c> with NO_FRAUD or INCONCLUSIVE releases it.
/// </summary>
internal static class SiuHoldGuard
{
    public static Task<bool> IsHeldAsync(ClaimsDbContext db, ClaimId claimId, CancellationToken cancellationToken) =>
        db.FraudScores.AnyAsync(f => f.ClaimId == claimId && (f.SiuStatus == FraudScoreRow.SiuOpen || f.SiuStatus == FraudScoreRow.SiuConfirmed), cancellationToken);
}

/// <summary>Gathers the <see cref="FraudFacts"/> of a claim from CLM's own tables.</summary>
internal sealed class FraudFactsReader(ClaimsDbContext db, IClaimFinancialGuard financials)
{
    public async Task<FraudFacts> ReadAsync(ClaimRow claim, CancellationToken cancellationToken)
    {
        var lateDays = Math.Max(0, claim.NoticeOn.DaysSince(claim.LossDate));
        var from = claim.LossDate.AddDays(-365);
        var prior = await db.Claims.CountAsync(
            c => c.LegalEntityId == claim.LegalEntityId && c.InsuredPartyId == claim.InsuredPartyId && c.ClaimId != claim.ClaimId
                && c.Status != ClaimStates.Draft && c.LossDate >= from && c.LossDate <= claim.LossDate, cancellationToken).ConfigureAwait(false);

        var exposureIds = await db.Exposures.Where(e => e.ClaimId == claim.ClaimId && e.Status == ClaimStates.Open).Select(e => e.ExposureId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var reserve = exposureIds.Count == 0
            ? 0m
            : (await financials.PositionsAsync(claim.ClaimId, exposureIds, cancellationToken).ConfigureAwait(false)).Sum(p => p.OpenReserve);

        // Same masked IBAN held by a different party on another claim. TODO(hardening): compare the full account identity through BIL, not the mask.
        var reuse = await (
            from mine in db.PayeeAccounts
            where mine.ClaimId == claim.ClaimId && mine.LegalEntityId == claim.LegalEntityId
            join other in db.PayeeAccounts on mine.MaskedIban equals other.MaskedIban
            where other.ClaimId != claim.ClaimId && other.PartyId != mine.PartyId && other.LegalEntityId == claim.LegalEntityId
            select other.PayeeAccountId).AnyAsync(cancellationToken).ConfigureAwait(false);
        return new FraudFacts(lateDays, prior, reserve, reuse);
    }
}

/// <summary>
/// Scores a claim with the rule set (REQ-CLM-201..209): late report, repeat claimant, high reserve and bank account reuse, each a CEL condition with a weight in
/// the versioned <see cref="FraudRuleSet"/>. Every call stores a <c>clm.fraud_score</c> row with the rule version and hash. A score at or above the threshold
/// moves the claim to UnderInvestigation, opens an SIU case and raises one WRK task in the SIU queue; while a case is open a further score opens no
/// second case or task, and <see cref="SiuHoldGuard"/> refuses new payment sets. Events carry the case id only, never claimant data.
/// A case is concluded by <c>clm.Siu.conclude</c> (<c>ConcludeSiuHandler</c>). TODO(hardening): case notes belong to the SIU work package.
/// TODO(hardening): sum insured from the POL snapshot instead of the absolute reserve limit; retry a missing SIU task from a sweeper.
/// </summary>
internal sealed partial class ScoreFraudHandler(
    ClaimsDbContext db,
    RequestContext context,
    IClock clock,
    IEventPublisher events,
    ClaimProtection protection,
    FraudFactsReader factsReader,
    IServiceProvider services,
    ILogger<ScoreFraudHandler> logger) : ICommandHandler<ScoreFraud, FraudScoreResponse>
{
    /// <summary>The WRK pattern of an SIU case (seeded by WRK, raising module CLM).</summary>
    public const string SiuPattern = "WRK-CLM-SIU";

    public async Task<Result<FraudScoreResponse>> HandleAsync(ScoreFraud command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var legalEntity = protection.Current(context);
        var claim = await ClaimSupport.LoadAsync(db, legalEntity, request.ClaimId, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return ClaimSupport.NotFound("claim");
        }

        if (claim.Status != ClaimStates.Open)
        {
            return DomainError.Of(ModuleCode.CLM, "ILLEGAL-TRANSITION", "Only an open claim can be scored.");
        }

        var facts = await factsReader.ReadAsync(claim, cancellationToken).ConfigureAwait(false);
        var outcome = FraudScorer.Default.Score(facts);
        var now = clock.Now;
        var open = await db.FraudScores.Where(f => f.ClaimId == claim.ClaimId && (f.SiuStatus == FraudScoreRow.SiuOpen || f.SiuStatus == FraudScoreRow.SiuConfirmed)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var opens = outcome.ThresholdExceeded && open is null;

        var row = new FraudScoreRow
        {
            ScoreId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            Jurisdiction = claim.Jurisdiction,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            ClaimId = claim.ClaimId,
            RuleVersion = outcome.RuleVersion,
            RuleHash = outcome.RuleHash,
            Score = outcome.Score,
            Threshold = outcome.Threshold,
            Band = outcome.Band,
            ThresholdExceeded = outcome.ThresholdExceeded,
            Indicators = JsonSerializer.Serialize(outcome.Indicators.Select(i => new { code = i.Code, weight = i.Weight })),
            ScoredAt = now,
        };

        if (opens)
        {
            var moved = ClaimStateModel.Fire(ClaimStates.FromColumns(claim.Status, claim.SubStatus), ClaimTrigger.Investigate);
            if (moved.IsFailure)
            {
                return moved.Error!;
            }

            (claim.Status, claim.SubStatus) = ClaimStates.ToColumns(moved.Value);
            claim.UpdatedAt = now;
            claim.RecordVersion++;
            row.SiuCaseId = Guid.CreateVersion7();
            row.SiuStatus = FraudScoreRow.SiuOpen;
        }

        db.FraudScores.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ClaimSupport.Stale();
        }
        catch (DbUpdateException ex) when (ClaimSupport.IsUniqueViolation(ex, "ux_fraud_score_siu_open"))
        {
            return ClaimSupport.Stale();
        }

        if (opens)
        {
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(SiuCaseOpenedV1.Descriptor), ClaimEvents.AggregateType, claim.ClaimId.Value.ToString(),
                new SiuCaseOpenedV1 { CaseId = row.SiuCaseId!.Value },
                BusinessKeys.Empty.With("claimId", claim.ClaimId.Value.ToString())));

            row.SiuActivityId = await RaiseTaskAsync(claim.ClaimId, row.SiuCaseId.Value, cancellationToken).ConfigureAwait(false);
            if (row.SiuActivityId is not null)
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var caseRow = opens ? row : open;
        return new FraudScoreResponse
        {
            ScoreId = row.ScoreId,
            ClaimId = claim.ClaimId,
            RuleVersion = row.RuleVersion,
            Score = row.Score,
            Threshold = row.Threshold,
            ThresholdExceeded = row.ThresholdExceeded,
            Band = row.Band switch { "HIGH" => FraudScoreResponse.BandValue.High, "MEDIUM" => FraudScoreResponse.BandValue.Medium, _ => FraudScoreResponse.BandValue.Low },
            Indicators = [.. outcome.Indicators.Select(i => new FraudIndicator { Code = i.Code, Weight = i.Weight })],
            CaseData = new FraudCaseData
            {
                SiuHold = caseRow is not null,
                SiuCaseId = caseRow?.SiuCaseId,
                SiuActivityId = caseRow?.SiuActivityId,
                CaseOpened = opens,
            },
            ClaimSubStatus = claim.SubStatus,
            ScoredAt = now,
        };
    }

    private async Task<Guid?> RaiseTaskAsync(ClaimId claimId, Guid caseId, CancellationToken cancellationToken)
    {
        if (services.GetService(typeof(IWorkActivityService)) is not IWorkActivityService work)
        {
            LogUnavailable(logger, caseId);
            return null;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"clm-siu|create|{caseId:D}"));
        try
        {
            var created = await work.CreateAsync(
                new ActivityCreateRequest
                {
                    PatternCode = SiuPattern,
                    PrimaryObject = new ObjectRef(ModuleCode.CLM, "Claim", claimId.Value.ToString("D")),
                    RaisingModule = ModuleCode.CLM,
                    CauseRef = $"siu:{caseId:D}",
                },
                new CommandOptions(IdempotencyKey.From(new Guid(hash.AsSpan(0, 16)))),
                cancellationToken).ConfigureAwait(false);
            return created.ActivityId.Value;
        }
        catch (DomainException ex)
        {
            LogFailed(logger, ex, caseId);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Work service is not available; SIU case {CaseId} has no task.")]
    private static partial void LogUnavailable(ILogger logger, Guid caseId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The work task of SIU case {CaseId} could not be raised.")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid caseId);
}

/// <summary>Audit facts of <c>clm.Fraud.score</c>: score, band and rule version; no claimant data.</summary>
internal sealed class ScoreFraudAuditor : ICommandAuditor<ScoreFraud, FraudScoreResponse>
{
    public CommandAuditFacts Describe(ScoreFraud command, Result<FraudScoreResponse>? result)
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
                    new { score = (int?)null },
                    new { score = (int?)success.Value.Score, band = success.Value.Band.ToString(), ruleVersion = success.Value.RuleVersion, siuCaseOpened = success.Value.CaseData.CaseOpened }),
            };
    }
}
