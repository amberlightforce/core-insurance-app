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

/// <summary><c>pol.Job.resolveConflicts</c>: decides open rebase conflicts of a job's current draft.</summary>
internal sealed record ResolveConflicts(JobResolveConflictsRequest Request) : ICommand<JobResolveConflictsResponse>;

internal sealed class ResolveConflictsValidator : AbstractValidator<ResolveConflicts>
{
    public ResolveConflictsValidator()
    {
        RuleFor(c => c.Request.VersionNo).InclusiveBetween(1, QuoteVersioning.MaxVersions);
        RuleFor(c => c.Request.ExpectedRecordVersion).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.Resolutions).NotEmpty().Must(r => r.Count <= 200);
    }
}

/// <summary>
/// Decides rebase conflicts (REQ-POL-102): per conflict ACCEPT_YOURS (the draft takes your value, or your element comes back) or
/// DISCARD_YOURS (it keeps the other transaction's value, as the rebase left it). Every decision records actor and time, and all
/// decisions apply together or none. A repeated, unknown or already decided conflict id is a validation failure.
/// TODO(hardening): authority <c>POL.ConflictResolution</c> above a premium threshold needs the priced effect of a resolution.
/// </summary>
internal sealed class ResolveConflictsHandler(
    PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, JobLeases leases)
    : ICommandHandler<ResolveConflicts, JobResolveConflictsResponse>
{
    public async Task<Result<JobResolveConflictsResponse>> HandleAsync(ResolveConflicts command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var now = clock.Now;
        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var loaded = await JobSupport.LoadAsync(db, legalEntity, request.JobId, request.VersionNo, cancellationToken).ConfigureAwait(false);
        if (loaded is not var (job, version))
        {
            return JobSupport.NotFound("job or quote version");
        }

        if (QuoteVersioning.CheckRecordVersion(job, request.ExpectedRecordVersion) is { } stale)
        {
            return stale;
        }

        if (version.VersionNo != job.CurrentVersionNo)
        {
            return JobSupport.Stale();
        }

        if (Codes.Parse<JobState>(job.State) != JobState.Draft)
        {
            return DomainError.Of(ModuleCode.POL, "ILLEGAL-TRANSITION", $"A {job.State} job has no draft with conflicts to resolve.");
        }

        if (await leases.GuardAsync(job.JobId, context.Actor, now, cancellationToken).ConfigureAwait(false) is { } locked)
        {
            return locked;
        }

        var ids = request.Resolutions.Select(r => r.ConflictId).ToList();
        if (ids.Distinct().Count() != ids.Count)
        {
            return DomainError.Of(ModuleCode.POL, "VALIDATION", "A conflict can be decided once per call.");
        }

        var open = await db.JobConflicts.Where(c => c.JobId == job.JobId && c.VersionNo == version.VersionNo && c.State == "OPEN" && ids.Contains(c.ConflictId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (open.Count != ids.Count)
        {
            return DomainError.Of(ModuleCode.POL, "VALIDATION", "Every conflict must be an open conflict of this draft version.");
        }

        var tree = RiskTreeJson.Parse(version.RiskTree);
        var actor = context.Actor.ToString();
        foreach (var resolution in request.Resolutions)
        {
            var row = open.Single(c => c.ConflictId == resolution.ConflictId);
            if (resolution.Decision == JobConflictResolution.DecisionValue.AcceptYours)
            {
                RiskTreeJson.AcceptYours(tree, row.Section, row.ElementKey, row.Field, row.Kind, row.Yours);
                row.State = "ACCEPT_YOURS";
            }
            else
            {
                row.State = "DISCARD_YOURS";
            }

            row.DecidedBy = actor;
            row.DecidedAt = now;
        }

        version.RiskTree = JobSupport.Json(RiskTreeJson.FromNode(tree));
        version.DraftVersion++;
        version.RecordVersion++;
        version.UpdatedAt = now;
        JobSupport.AddParticipant(job, context.Actor);
        job.RecordVersion++;
        job.UpdatedAt = now;

        if (await QuoteVersioning.SaveAsync(db, cancellationToken).ConfigureAwait(false) is { } failed)
        {
            return failed;
        }

        var all = await db.JobConflicts.AsNoTracking().Where(c => c.JobId == job.JobId && c.VersionNo == version.VersionNo && c.State != "SUPERSEDED")
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Section).ThenBy(c => c.ElementKey).ThenBy(c => c.Field).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JobResolveConflictsResponse
        {
            JobId = job.JobId,
            VersionNo = version.VersionNo,
            DraftVersion = version.DraftVersion,
            RecordVersion = job.RecordVersion,
            Conflicts = [.. all.Select(ConflictViews.View)],
            OpenConflicts = all.Count(c => c.State == "OPEN"),
        };
    }
}

/// <summary>Audit facts of <c>pol.Job.resolveConflicts</c>: the job and the decisions (ids and decisions, no values).</summary>
internal sealed class ResolveConflictsAuditor : ICommandAuditor<ResolveConflicts, JobResolveConflictsResponse>
{
    public CommandAuditFacts Describe(ResolveConflicts command, Result<JobResolveConflictsResponse>? result)
    {
        var objectRef = ObjectRef.For(ModuleCode.POL, "Job", command.Request.JobId);
        if (result is not { IsSuccess: true } success)
        {
            return new CommandAuditFacts { ObjectRef = objectRef };
        }

        return new CommandAuditFacts
        {
            ObjectRef = objectRef,
            BusinessKeys = BusinessKeys.Empty.With("jobId", success.Value.JobId.Value.ToString()),
            Changes = AuditDiff.Compute(
                null,
                new
                {
                    decisions = command.Request.Resolutions.Select(r => $"{r.ConflictId}:{r.Decision}").ToArray(),
                    openConflicts = success.Value.OpenConflicts,
                }),
        };
    }
}
