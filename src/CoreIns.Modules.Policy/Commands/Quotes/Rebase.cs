using CoreIns.Modules.Policy.Commands.Change;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.Domain;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Policy.Commands.Quotes;

/// <summary>Maps stored conflicts to their contract view.</summary>
internal static class ConflictViews
{
    public static JobConflict View(JobConflictRow row) => new()
    {
        ConflictId = row.ConflictId,
        Path = RiskTreeJson.Path(row.Section, row.ElementKey, row.Field),
        Section = row.Section switch
        {
            "vehicles" => JobConflict.SectionValue.Vehicles,
            "drivers" => JobConflict.SectionValue.Drivers,
            "coverages" => JobConflict.SectionValue.Coverages,
            _ => JobConflict.SectionValue.QuestionSets,
        },
        ElementKey = row.ElementKey,
        Field = row.Field,
        Kind = row.Kind switch
        {
            "ELEMENT_REMOVED_BY_OTHER" => JobConflict.KindValue.ElementRemovedByOther,
            "ELEMENT_REMOVED_BY_YOU" => JobConflict.KindValue.ElementRemovedByYou,
            _ => JobConflict.KindValue.FieldChanged,
        },
        Original = row.Original,
        Yours = row.Yours,
        Theirs = row.Theirs,
        Rule = row.Rule,
        State = row.State switch
        {
            "ACCEPT_YOURS" => JobConflict.StateValue.AcceptYours,
            "DISCARD_YOURS" => JobConflict.StateValue.DiscardYours,
            "SUPERSEDED" => JobConflict.StateValue.Superseded,
            _ => JobConflict.StateValue.Open,
        },
        DecidedBy = row.DecidedBy,
        DecidedAt = row.DecidedAt,
    };
}

/// <summary><c>pol.Job.rebase</c>: re-applies a preempted policy change job's draft onto the term's new head.</summary>
internal sealed record Rebase(JobRebaseRequest Request) : ICommand<JobRebaseResponse>;

internal sealed class RebaseValidator : AbstractValidator<Rebase>
{
    public RebaseValidator()
    {
        RuleFor(c => c.Request.VersionNo).InclusiveBetween(1, QuoteVersioning.MaxVersions);
        RuleFor(c => c.Request.ExpectedRecordVersion).GreaterThanOrEqualTo(1);
    }
}

/// <summary>
/// Handles preemption (REQ-POL-064): when another transaction was bound on the term after the change job started, the job's draft is
/// merged three ways with the term's risk at the effective date now (<see cref="RiskTreeJson.Merge"/>): your own edits apply silently,
/// the other side's edits are taken over, and anything both touched differently, or that was removed on one side and changed on the
/// other, becomes a stored conflict (never dropped, REQ-POL-101) that holds the other side's value until
/// <c>pol.Job.resolveConflicts</c> decides it. The job's base transaction moves to the new head. A Quoted job is first branched into a
/// new Draft version; its old quote is superseded. Bind refuses a job with open conflicts. A job that is not preempted is
/// <c>POL-ERR-NOT-PREEMPTED</c>. TODO(hardening): the product conflict rule per field group (REQ-PFC-136, REQ-POL-103 referral) and
/// the OOS check of the effective time against the new head.
/// </summary>
internal sealed class RebaseHandler(
    PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, ChangeHistory history, JobLeases leases)
    : ICommandHandler<Rebase, JobRebaseResponse>
{
    public async Task<Result<JobRebaseResponse>> HandleAsync(Rebase command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var now = clock.Now;
        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var loaded = await JobSupport.LoadAsync(db, legalEntity, request.JobId, request.VersionNo, cancellationToken).ConfigureAwait(false);
        if (loaded is not var (job, version))
        {
            return JobSupport.NotFound("job or quote version");
        }

        if (job.JobType != ChangeNames.JobType || job.TargetTermId is not { } termId || job.BaseTransactionId is not { } previousBase)
        {
            return DomainError.Of(ModuleCode.POL, "ILLEGAL-TRANSITION", "Only a policy change job can be rebased onto a newer head.");
        }

        if (QuoteVersioning.CheckRecordVersion(job, request.ExpectedRecordVersion) is { } stale)
        {
            return stale;
        }

        if (version.VersionNo != job.CurrentVersionNo)
        {
            return JobSupport.Stale();
        }

        var state = Codes.Parse<JobState>(job.State);
        if (state is not (JobState.Draft or JobState.Quoted))
        {
            return DomainError.Of(ModuleCode.POL, "ILLEGAL-TRANSITION", $"A {job.State} job cannot be rebased.");
        }

        if (await leases.GuardAsync(job.JobId, context.Actor, now, cancellationToken).ConfigureAwait(false) is { } locked)
        {
            return locked;
        }

        var term = await history.LoadAsync(legalEntity, termId, false, cancellationToken).ConfigureAwait(false);
        if (term.IsFailure)
        {
            return term.Error!;
        }

        if (ChangeHistory.GuardState(term.Value, job.EffectiveAt) is { } refused)
        {
            return refused;
        }

        var head = term.Value.Term.HeadTransactionId;
        if (head == previousBase)
        {
            return DomainError.Of(ModuleCode.POL, "NOT-PREEMPTED", "The term's head is still the transaction this change started on; there is nothing to rebase.");
        }

        var theirsSegment = await db.Segments.AsNoTracking().SingleOrDefaultAsync(
            s => s.TermId == termId && s.RecordedTo == null && s.ValidFrom <= job.EffectiveAt && job.EffectiveAt < s.ValidTo, cancellationToken).ConfigureAwait(false);
        if (theirsSegment is null)
        {
            return DomainError.Of(ModuleCode.POL, "SEGMENT-INVARIANT", "The term has no current segment at the effective date.");
        }

        var originalJson = job.BaseRiskTree ?? await OriginalAsync(term.Value, job, termId, previousBase, cancellationToken).ConfigureAwait(false);
        if (originalJson is null)
        {
            return DomainError.Of(ModuleCode.POL, "VALIDATION", "The risk this change started from is not known; start the change again.");
        }

        var target = version;
        var branched = false;
        if (state == JobState.Quoted)
        {
            var created = QuoteVersioning.Branch(db, job, version, version, context, now);
            if (created.IsFailure)
            {
                return created.Error!;
            }

            target = created.Value;
            branched = true;
        }

        var merge = RiskTreeJson.Merge(RiskTreeJson.Parse(originalJson), RiskTreeJson.Parse(target.RiskTree), RiskTreeJson.Parse(theirsSegment.Snapshot));
        var rebased = RiskTreeJson.FromNode(merge.Tree);
        target.RiskTree = JobSupport.Json(rebased);
        target.DraftVersion++;
        target.UpdatedAt = now;
        if (!branched)
        {
            target.RecordVersion++;
        }

        // Conflicts of an earlier rebase are history now.
        var earlier = await db.JobConflicts.Where(c => c.JobId == job.JobId && c.State == "OPEN").ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var old in earlier)
        {
            old.State = "SUPERSEDED";
        }

        var rows = merge.Conflicts.Select(c => new JobConflictRow
        {
            ConflictId = Guid.CreateVersion7(),
            JobId = job.JobId,
            LegalEntityId = legalEntity,
            VersionNo = target.VersionNo,
            BaseTransactionId = head,
            Section = c.Section,
            ElementKey = c.ElementKey,
            Field = c.Field,
            Kind = c.Kind,
            Original = c.Original,
            Yours = c.Yours,
            Theirs = c.Theirs,
            Rule = RiskTreeJson.Manual,
            State = "OPEN",
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
        }).ToList();
        db.JobConflicts.AddRange(rows);

        job.BaseTransactionId = head;
        job.BaseRiskTree = theirsSegment.Snapshot;
        JobSupport.AddParticipant(job, context.Actor);
        if (!branched)
        {
            job.RecordVersion++;
        }

        job.UpdatedAt = now;

        if (await QuoteVersioning.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } failed)
        {
            return failed;
        }

        return new JobRebaseResponse
        {
            JobId = job.JobId,
            State = Codes.Api(Codes.Parse<JobState>(job.State)),
            RecordVersion = job.RecordVersion,
            PreviousBaseTransactionId = previousBase.Value,
            BaseTransactionId = head.Value,
            AppliedChanges = merge.Applied,
            RebasedDraft = new JobRebasedDraft { VersionNo = target.VersionNo, QuoteId = target.QuoteId, DraftVersion = target.DraftVersion, RiskTree = rebased },
            Conflicts = [.. rows.Select(ConflictViews.View)],
            OpenConflicts = rows.Count,
        };
    }

    /// <summary>The term's risk at the effective date as it stood when the base transaction was recorded (jobs started before the job kept it).</summary>
    private async Task<string?> OriginalAsync(TermHistory term, JobRow job, PolicyTermId termId, PolicyTransactionId baseTransaction, CancellationToken cancellationToken)
    {
        var recordedAt = term.Transactions.FirstOrDefault(t => t.TransactionId == baseTransaction)?.RecordedAt;
        if (recordedAt is not { } at)
        {
            return null;
        }

        return await db.Segments.AsNoTracking()
            .Where(s => s.TermId == termId && s.RecordedFrom <= at && (s.RecordedTo == null || s.RecordedTo > at) && s.ValidFrom <= job.EffectiveAt && job.EffectiveAt < s.ValidTo)
            .Select(s => s.Snapshot).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Audit facts of <c>pol.Job.rebase</c>: the job, the heads and the counts (no risk data).</summary>
internal sealed class RebaseAuditor : ICommandAuditor<Rebase, JobRebaseResponse>
{
    public CommandAuditFacts Describe(Rebase command, Result<JobRebaseResponse>? result)
    {
        var objectRef = ObjectRef.For(ModuleCode.POL, "Job", command.Request.JobId);
        if (result is not { IsSuccess: true } success)
        {
            return new CommandAuditFacts { ObjectRef = objectRef };
        }

        var r = success.Value;
        return new CommandAuditFacts
        {
            ObjectRef = objectRef,
            BusinessKeys = BusinessKeys.Empty.With("jobId", r.JobId.Value.ToString()),
            Changes = AuditDiff.Compute(
                new { baseTransactionId = r.PreviousBaseTransactionId },
                new { baseTransactionId = r.BaseTransactionId, applied = r.AppliedChanges, openConflicts = r.OpenConflicts }),
        };
    }
}
