using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.Domain;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Authorization;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Dapper;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Policy.Commands.Quotes;

/// <summary>The edit lease of a job's draft (REQ-POL-055, BO-POL-04): taking, renewing, guarding and viewing it.</summary>
internal sealed class JobLeases(PolicyDbContext db, IOptions<PolicyOptions> options)
{
    /// <summary>Permission of a supervisor who may release a lease held by someone else.</summary>
    public const string ReleaseAnyPermission = "pol.Job.releaseAnyLease";

    public TimeSpan Duration => TimeSpan.FromMinutes(options.Value.LeaseMinutes);

    /// <summary>A lease blocks others while it is neither released nor expired.</summary>
    public static bool Active(JobLeaseRow lease, Instant now) => lease.ReleasedAt is null && lease.ExpiresAt > now;

    public static DomainError Locked(string holder, Instant since, Instant expiresAt) =>
        new(ErrorCode.For(ModuleCode.POL, "LOCKED"), "The draft is being edited by someone else (edit lease, REQ-POL-055).")
        {
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["holder"] = holder, ["since"] = since.ToString(), ["expiresAt"] = expiresAt.ToString() },
        };

    public static JobLease View(JobId jobId, JobLeaseRow row, Instant now, bool? renewed = null) => new()
    {
        JobId = jobId, Holder = row.Holder, AcquiredAt = row.AcquiredAt, ExpiresAt = row.ExpiresAt, ReleasedAt = row.ReleasedAt, Held = Active(row, now), Renewed = renewed,
    };

    /// <summary>
    /// Used by editing commands: another actor's unexpired lease refuses the edit with POL-ERR-LOCKED; the holder's own lease is
    /// renewed (activity extends it). Saved with the caller's own changes.
    /// </summary>
    public async Task<DomainError?> GuardAsync(JobId jobId, ActorRef actor, Instant now, CancellationToken cancellationToken)
    {
        var lease = await db.JobLeases.SingleOrDefaultAsync(l => l.JobId == jobId, cancellationToken).ConfigureAwait(false);
        if (lease is null || !Active(lease, now))
        {
            return null;
        }

        if (!string.Equals(lease.Holder, actor.ToString(), StringComparison.Ordinal))
        {
            return Locked(lease.Holder, lease.AcquiredAt, lease.ExpiresAt);
        }

        lease.ExpiresAt = now + Duration;
        return null;
    }

    /// <summary>
    /// Takes or renews the lease in one statement: the row is written only when it is free (none, released, expired) or already ours,
    /// so of two racing callers exactly one gets a row back.
    /// </summary>
    public async Task<Result<JobLease>> AcquireAsync(JobId jobId, LegalEntityId legalEntity, ActorRef actor, Instant now, CancellationToken cancellationToken)
    {
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() ?? throw new InvalidOperationException("The lease needs the command's transaction.");
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = db.Database.GetDbConnection();
        var holder = actor.ToString();
        var previous = await db.JobLeases.AsNoTracking().SingleOrDefaultAsync(l => l.JobId == jobId, cancellationToken).ConfigureAwait(false);
        var renewed = previous is not null && Active(previous, now) && string.Equals(previous.Holder, holder, StringComparison.Ordinal);
        var row = await connection.QuerySingleOrDefaultAsync<LeaseRecord>(new CommandDefinition(
            """
            INSERT INTO pol.job_lease (job_id, legal_entity_id, holder, acquired_at, expires_at, released_at)
            VALUES (@job, @le, @holder, @now, @expires, NULL)
            ON CONFLICT (job_id) DO UPDATE SET
                acquired_at = CASE WHEN pol.job_lease.holder = EXCLUDED.holder AND pol.job_lease.released_at IS NULL AND pol.job_lease.expires_at > @now
                                   THEN pol.job_lease.acquired_at ELSE EXCLUDED.acquired_at END,
                holder = EXCLUDED.holder, expires_at = EXCLUDED.expires_at, released_at = NULL
            WHERE pol.job_lease.legal_entity_id = @le
              AND (pol.job_lease.holder = EXCLUDED.holder OR pol.job_lease.released_at IS NOT NULL OR pol.job_lease.expires_at <= @now)
            RETURNING holder AS Holder, acquired_at AS AcquiredAt, expires_at AS ExpiresAt
            """,
            new { job = jobId.Value, le = legalEntity.Value, holder, now = now.ToUtcDateTime(), expires = (now + Duration).ToUtcDateTime() },
            transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (row is not null)
        {
            return new JobLease
            {
                JobId = jobId, Holder = row.Holder, AcquiredAt = ToInstant(row.AcquiredAt), ExpiresAt = ToInstant(row.ExpiresAt), Held = true, Renewed = renewed,
            };
        }

        var current = await connection.QuerySingleOrDefaultAsync<LeaseRecord>(new CommandDefinition(
            "SELECT holder AS Holder, acquired_at AS AcquiredAt, expires_at AS ExpiresAt FROM pol.job_lease WHERE job_id = @job AND legal_entity_id = @le",
            new { job = jobId.Value, le = legalEntity.Value }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return current is null
            ? JobSupport.NotFound("job")
            : Locked(current.Holder, ToInstant(current.AcquiredAt), ToInstant(current.ExpiresAt));
    }

    private static Instant ToInstant(DateTime utc) => Instant.FromUtcDateTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    private sealed class LeaseRecord
    {
        public string Holder { get; set; } = string.Empty;

        public DateTime AcquiredAt { get; set; }

        public DateTime ExpiresAt { get; set; }
    }
}

/// <summary><c>pol.Job.lease</c>: take or renew the edit lease of a Draft or Quoted job.</summary>
internal sealed record LeaseJob(JobLeaseRequest Request) : ICommand<JobLeaseResponse>;

internal sealed class LeaseJobValidator : AbstractValidator<LeaseJob>
{
    public LeaseJobValidator() => RuleFor(c => c.Request.JobId.Value).NotEmpty().WithErrorCode("JOB_REQUIRED");
}

/// <summary>
/// Gives the caller the edit lease (default 30 minutes, <c>Policy:LeaseMinutes</c>). The holder calling again renews it; anyone else gets
/// 409 <c>POL-ERR-LOCKED</c> with the holder and expiry until it expires or is released.
/// </summary>
internal sealed class LeaseJobHandler(PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, JobLeases leases)
    : ICommandHandler<LeaseJob, JobLeaseResponse>
{
    public async Task<Result<JobLeaseResponse>> HandleAsync(LeaseJob command, CancellationToken cancellationToken)
    {
        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.JobId == command.Request.JobId && j.LegalEntityId == legalEntity, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return JobSupport.NotFound("job");
        }

        if (Codes.Parse<JobState>(job.State) is not (JobState.Draft or JobState.Quoted))
        {
            return DomainError.Of(ModuleCode.POL, "ILLEGAL-TRANSITION", $"A {job.State} job has no draft to lease.");
        }

        var lease = await leases.AcquireAsync(job.JobId, legalEntity, context.Actor, clock.Now, cancellationToken).ConfigureAwait(false);
        return lease.IsFailure ? lease.Error! : new JobLeaseResponse { Lease = lease.Value };
    }
}

/// <summary>Audit facts of the lease commands: the job.</summary>
internal sealed class LeaseJobAuditor : ICommandAuditor<LeaseJob, JobLeaseResponse>
{
    public CommandAuditFacts Describe(LeaseJob command, Result<JobLeaseResponse>? result) =>
        new() { ObjectRef = ObjectRef.For(ModuleCode.POL, "Job", command.Request.JobId) };
}

/// <summary><c>pol.Job.releaseLease</c>: the holder, or a supervisor, gives the lease up.</summary>
internal sealed record ReleaseLease(JobReleaseLeaseRequest Request) : ICommand<JobReleaseLeaseResponse>;

internal sealed class ReleaseLeaseValidator : AbstractValidator<ReleaseLease>
{
    public ReleaseLeaseValidator() => RuleFor(c => c.Request.JobId.Value).NotEmpty().WithErrorCode("JOB_REQUIRED");
}

/// <summary>
/// Releases the lease (<c>released_at</c> is set, the row stays). The holder may; so may a caller with <c>pol.Job.releaseAnyLease</c>.
/// A lease that is already released or expired is returned as it is; a job that never had one is not found.
/// </summary>
internal sealed class ReleaseLeaseHandler(PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IPermissionEvaluator permissions)
    : ICommandHandler<ReleaseLease, JobReleaseLeaseResponse>
{
    public async Task<Result<JobReleaseLeaseResponse>> HandleAsync(ReleaseLease command, CancellationToken cancellationToken)
    {
        var now = clock.Now;
        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var lease = await db.JobLeases.SingleOrDefaultAsync(l => l.JobId == command.Request.JobId && l.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            return JobSupport.NotFound("lease");
        }

        if (JobLeases.Active(lease, now))
        {
            var mine = string.Equals(lease.Holder, context.Actor.ToString(), StringComparison.Ordinal);
            if (!mine && !permissions.Has(context, JobLeases.ReleaseAnyPermission))
            {
                return JobLeases.Locked(lease.Holder, lease.AcquiredAt, lease.ExpiresAt);
            }

            lease.ReleasedAt = now;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new JobReleaseLeaseResponse { Lease = JobLeases.View(command.Request.JobId, lease, now) };
    }
}

/// <summary>Audit facts of <c>pol.Job.releaseLease</c>: the job.</summary>
internal sealed class ReleaseLeaseAuditor : ICommandAuditor<ReleaseLease, JobReleaseLeaseResponse>
{
    public CommandAuditFacts Describe(ReleaseLease command, Result<JobReleaseLeaseResponse>? result) =>
        new() { ObjectRef = ObjectRef.For(ModuleCode.POL, "Job", command.Request.JobId) };
}
