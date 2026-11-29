using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace CoreIns.Platform.Jobs;

/// <summary>
/// A background job the platform can run, stop and schedule by code (<c>plt.Job.*</c>, BO-PLT-09). Modules register their jobs as
/// <c>IPlatformJob</c> services; only registered codes can be run, so the endpoints can never start arbitrary work.
/// </summary>
public interface IPlatformJob
{
    /// <summary>Stable code, lower-case with dots or dashes (for example <c>plt.audit.verify</c>).</summary>
    string Code { get; }

    /// <summary>One line for administrators.</summary>
    string Description { get; }

    /// <summary>Suggested schedule (five-field cron, UTC); nothing is scheduled until an administrator calls <c>plt.Job.schedule</c>.</summary>
    string? DefaultCron { get; }

    /// <summary>Runs the job on the worker. A thrown exception fails the run.</summary>
    Task RunAsync(IServiceProvider services, CancellationToken cancellationToken);
}

/// <summary>The registered jobs.</summary>
public sealed class JobCatalogue(IEnumerable<IPlatformJob> jobs)
{
    private readonly Dictionary<string, IPlatformJob> _jobs = jobs.ToDictionary(j => j.Code, StringComparer.Ordinal);

    /// <summary>All registered jobs.</summary>
    public IReadOnlyCollection<IPlatformJob> All => _jobs.Values;

    /// <summary>The job with the code, or null.</summary>
    public IPlatformJob? Find(string code) => _jobs.GetValueOrDefault(code);
}

/// <summary>
/// The scheduler behind <c>plt.Job.*</c>. The Host implements it over Hangfire; tests replace it. A queued run is executed by
/// <see cref="JobRunner.ExecuteAsync"/> and a recurring one by <see cref="JobRunner.ExecuteScheduledAsync"/>.
/// </summary>
public interface IJobScheduler
{
    /// <summary>Queues the run for the worker; returns the scheduler's job id.</summary>
    Task<string> EnqueueAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>Creates or replaces the recurring schedule of a job. Throws <see cref="ArgumentException"/> for a cron expression it cannot read.</summary>
    Task ScheduleAsync(string jobCode, string cron, CancellationToken cancellationToken);

    /// <summary>Removes the recurring schedule of a job (a no-op when there is none).</summary>
    Task UnscheduleAsync(string jobCode, CancellationToken cancellationToken);

    /// <summary>Deletes a queued scheduler job so it never starts (best effort).</summary>
    Task DeleteAsync(string schedulerJobId, CancellationToken cancellationToken);
}

/// <summary>Entry points the scheduler invokes on the worker. Public because Hangfire stores the method in its job.</summary>
public sealed class JobRunner(IServiceProvider services)
{
    /// <summary>Runs a queued run (does nothing when it was cancelled or is unknown).</summary>
    public async Task ExecuteAsync(Guid runId, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<JobStore>();
        var code = await store.StartAsync(runId, cancellationToken).ConfigureAwait(false);
        if (code is null)
        {
            return;
        }

        var job = services.GetRequiredService<JobCatalogue>().Find(code);
        if (job is null)
        {
            await store.FinishAsync(runId, "Failed", $"Job '{code}' is no longer registered.", CancellationToken.None).ConfigureAwait(false);
            return;
        }

        try
        {
            await using var scope = services.CreateAsyncScope();
            await job.RunAsync(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
            await store.FinishAsync(runId, "Succeeded", null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await store.FinishAsync(runId, "Cancelled", "The run was cancelled while it was running.", CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A job may fail in any way; the run records it and the worker carries on.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            await store.FinishAsync(runId, "Failed", $"{ex.GetType().Name}: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Entry of the recurring schedule: records a scheduled run and executes it (skipped when the schedule was switched off).</summary>
    public async Task ExecuteScheduledAsync(string jobCode, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<JobStore>();
        if (!await store.ScheduleEnabledAsync(jobCode, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var runId = Guid.CreateVersion7();
        await store.InsertRunAsync(runId, jobCode, "Schedule", "system:schedule", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(runId, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed record JobRunRow(
    Guid RunId, string JobCode, string Trigger, string Status, string RequestedBy, Instant QueuedAt, Instant? StartedAt, Instant? FinishedAt, string? Error)
{
    public JobHistoryItem ToView() => new()
    {
        RunId = RunId,
        JobCode = JobCode,
        Trigger = Trigger == "Schedule" ? JobHistoryItem.TriggerValue.Schedule : JobHistoryItem.TriggerValue.Manual,
        Status = Enum.Parse<JobRunStatus>(Status),
        RequestedBy = RequestedBy,
        QueuedAt = QueuedAt.ToString(),
        StartedAt = StartedAt?.ToString(),
        FinishedAt = FinishedAt?.ToString(),
        Error = Error,
    };
}

/// <summary>Storage of job runs and schedules (tables <c>plt.job_run</c> and <c>plt.job_schedule</c>). Public so Hangfire entry points resolve it; use through <see cref="JobRunner"/>.</summary>
public sealed class JobStore(NpgsqlDataSource dataSource, IClock clock)
{
    private const int MaxErrorLength = 2000;

    internal async Task InsertRunAsync(Guid runId, string jobCode, string trigger, string requestedBy, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "INSERT INTO plt.job_run (run_id, job_code, trigger, status, requested_by, queued_at) VALUES (@id, @code, @trigger, 'Queued', @by, @at)");
        command.Parameters.Add(new NpgsqlParameter<Guid>("id", runId));
        command.Parameters.Add(new NpgsqlParameter<string>("code", jobCode));
        command.Parameters.Add(new NpgsqlParameter<string>("trigger", trigger));
        command.Parameters.Add(new NpgsqlParameter<string>("by", requestedBy));
        command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = clock.Now.ToUtcDateTime() });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetSchedulerJobIdAsync(Guid runId, string schedulerJobId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("UPDATE plt.job_run SET scheduler_job_id = @sid WHERE run_id = @id");
        command.Parameters.Add(new NpgsqlParameter<string>("sid", schedulerJobId));
        command.Parameters.Add(new NpgsqlParameter<Guid>("id", runId));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Queued to Running; returns the job code, or null when the run is unknown or no longer queued.</summary>
    internal async Task<string?> StartAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "UPDATE plt.job_run SET status = 'Running', started_at = @at WHERE run_id = @id AND status = 'Queued' RETURNING job_code");
        command.Parameters.Add(new NpgsqlParameter<Guid>("id", runId));
        command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = clock.Now.ToUtcDateTime() });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    internal async Task FinishAsync(Guid runId, string status, string? error, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "UPDATE plt.job_run SET status = @status, finished_at = @at, error = @error WHERE run_id = @id AND status IN ('Queued', 'Running')");
        command.Parameters.Add(new NpgsqlParameter<Guid>("id", runId));
        command.Parameters.Add(new NpgsqlParameter<string>("status", status));
        command.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = error is null ? DBNull.Value : error.Length > MaxErrorLength ? error[..MaxErrorLength] : error });
        command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = clock.Now.ToUtcDateTime() });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True when a run of the job is queued or running.</summary>
    internal async Task<bool> HasActiveRunAsync(string jobCode, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT EXISTS (SELECT 1 FROM plt.job_run WHERE job_code = @code AND status IN ('Queued', 'Running'))");
        command.Parameters.Add(new NpgsqlParameter<string>("code", jobCode));
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Cancels the queued runs of a job; returns the scheduler job ids to delete and the number of runs that are already running.</summary>
    internal async Task<(IReadOnlyList<string?> SchedulerJobIds, int Running)> CancelQueuedAsync(string jobCode, CancellationToken cancellationToken)
    {
        var ids = new List<string?>();
        await using (var cancel = dataSource.CreateCommand(
            "UPDATE plt.job_run SET status = 'Cancelled', finished_at = @at, error = 'Cancelled by plt.Job.stop.' WHERE job_code = @code AND status = 'Queued' RETURNING scheduler_job_id"))
        {
            cancel.Parameters.Add(new NpgsqlParameter<string>("code", jobCode));
            cancel.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = clock.Now.ToUtcDateTime() });
            await using var reader = await cancel.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(reader.IsDBNull(0) ? null : reader.GetString(0));
            }
        }

        await using var running = dataSource.CreateCommand("SELECT count(*) FROM plt.job_run WHERE job_code = @code AND status = 'Running'");
        running.Parameters.Add(new NpgsqlParameter<string>("code", jobCode));
        return (ids, (int)(long)(await running.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!);
    }

    internal async Task<bool> ScheduleEnabledAsync(string jobCode, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT enabled FROM plt.job_schedule WHERE job_code = @code");
        command.Parameters.Add(new NpgsqlParameter<string>("code", jobCode));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    internal async Task UpsertScheduleAsync(string jobCode, string cron, bool enabled, string by, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            INSERT INTO plt.job_schedule (job_code, cron, enabled, updated_by, updated_at) VALUES (@code, @cron, @enabled, @by, @at)
            ON CONFLICT (job_code) DO UPDATE SET cron = EXCLUDED.cron, enabled = EXCLUDED.enabled, updated_by = EXCLUDED.updated_by, updated_at = EXCLUDED.updated_at
            """);
        command.Parameters.Add(new NpgsqlParameter<string>("code", jobCode));
        command.Parameters.Add(new NpgsqlParameter<string>("cron", cron));
        command.Parameters.Add(new NpgsqlParameter<bool>("enabled", enabled));
        command.Parameters.Add(new NpgsqlParameter<string>("by", by));
        command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = clock.Now.ToUtcDateTime() });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Disables the schedule of a job; true when it was enabled.</summary>
    internal async Task<bool> DisableScheduleAsync(string jobCode, string by, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "UPDATE plt.job_schedule SET enabled = false, updated_by = @by, updated_at = @at WHERE job_code = @code AND enabled RETURNING 1");
        command.Parameters.Add(new NpgsqlParameter<string>("code", jobCode));
        command.Parameters.Add(new NpgsqlParameter<string>("by", by));
        command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = clock.Now.ToUtcDateTime() });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    internal async Task<Result<JobHistoryPage>> HistoryAsync(string? jobCode, string? status, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (!KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take)
            || !KeysetPaging.TryDecode(cursor, 2, out var parts)
            || (parts is not null && (!KeysetPaging.TryLong(parts[0], out _) || !Guid.TryParse(parts[1], out _)))
            || (status is not null && status is not ("Queued" or "Running" or "Succeeded" or "Failed" or "Cancelled")))
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, "cursor is malformed, limit is outside 1..200 or status is unknown.");
        }

        await using var command = dataSource.CreateCommand(
            """
            SELECT run_id, job_code, trigger, status, requested_by, queued_at, started_at, finished_at, error
              FROM plt.job_run
             WHERE (@code::text IS NULL OR job_code = @code) AND (@status::text IS NULL OR status = @status)
               AND (@after_at::timestamptz IS NULL OR (queued_at, run_id) < (@after_at, @after_id))
             ORDER BY queued_at DESC, run_id DESC
             LIMIT @take
            """);
        command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = (object?)jobCode ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = (object?)status ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("after_at", NpgsqlDbType.TimestampTz)
        {
            Value = parts is null ? DBNull.Value : new DateTime(long.Parse(parts[0], CultureInfo.InvariantCulture), DateTimeKind.Utc),
        });
        command.Parameters.Add(new NpgsqlParameter("after_id", NpgsqlDbType.Uuid) { Value = parts is null ? DBNull.Value : Guid.Parse(parts[1]) });
        command.Parameters.Add(new NpgsqlParameter<int>("take", take + 1));
        var rows = new List<JobRunRow>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new JobRunRow(
                    reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(5)),
                    reader.IsDBNull(6) ? null : Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(6)),
                    reader.IsDBNull(7) ? null : Instant.FromUtcDateTime(reader.GetFieldValue<DateTime>(7)),
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
        }

        var (page, next) = KeysetPaging.Slice(rows, take, r => KeysetPaging.Encode(KeysetPaging.Part(r.QueuedAt.ToUtcDateTime().Ticks), KeysetPaging.Part(r.RunId)));
        return new JobHistoryPage { Items = [.. page.Select(r => r.ToView())], NextCursor = next, Limit = take };
    }
}

/// <summary>Verifies the audit hash chain of the previous UTC day (a failed run is an alert for the compliance officer).</summary>
internal sealed class AuditVerifyJob : IPlatformJob
{
    public const string JobCode = "plt.audit.verify";

    public string Code => JobCode;

    public string Description => "Verifies the audit hash chain of the previous UTC day.";

    public string? DefaultCron => "30 3 * * *";

    public async Task RunAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var day = services.GetRequiredService<IClock>().Now.UtcDate.AddDays(-1);
        var result = await services.GetRequiredService<AuditChainVerifier>().VerifyAsync(day, cancellationToken).ConfigureAwait(false);
        if (!result.IsValid)
        {
            throw new InvalidOperationException($"The audit chain of {day.Value:yyyy-MM-dd} is broken at sequence {result.BrokenAtSequence}: {result.Problem}");
        }
    }
}

/// <summary>Permission names of the job operations (BO-PLT-09); granted in <c>permissions/plt.json</c>.</summary>
internal static class JobPermissions
{
    public const string Run = "plt.Job.run";
    public const string Stop = "plt.Job.stop";
    public const string Schedule = "plt.Job.schedule";
    public const string History = "plt.Job.history";
}

/// <summary>Error names of the job operations.</summary>
internal static class JobErrors
{
    public const string NotRunnable = "NOT-RUNNABLE";
}

internal static partial class JobInput
{
    [GeneratedRegex("^[a-z][a-z0-9._-]{2,63}$", RegexOptions.CultureInvariant)]
    public static partial Regex CodePattern();

    /// <summary>Five whitespace-separated cron fields of cron characters (the scheduler does the full parse).</summary>
    [GeneratedRegex(@"^\S+( \S+){4}$", RegexOptions.CultureInvariant)]
    public static partial Regex CronPattern();

    [GeneratedRegex(@"^[0-9A-Za-z*/,\-?#]+$", RegexOptions.CultureInvariant)]
    public static partial Regex CronFieldPattern();

    public static bool ValidCron(string? cron) =>
        cron is { Length: <= 100 } && CronPattern().IsMatch(cron) && cron.Split(' ').All(f => CronFieldPattern().IsMatch(f));
}

// ---- plt.Job.run ----

internal sealed record RunJob(JobRunRequest Request) : ICommand<JobRunResponse>;

internal sealed class RunJobValidator : AbstractValidator<RunJob>
{
    public RunJobValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.JobCode).Matches(JobInput.CodePattern()).When(c => c.Request is not null);
    }
}

internal sealed class RunJobHandler(JobCatalogue catalogue, JobStore store, IJobScheduler scheduler, RequestContext context, IClock clock) : ICommandHandler<RunJob, JobRunResponse>
{
    public async Task<Result<JobRunResponse>> HandleAsync(RunJob command, CancellationToken cancellationToken)
    {
        var code = command.Request.JobCode;
        if (catalogue.Find(code) is null)
        {
            return DomainError.Of(ModuleCode.PLT, JobErrors.NotRunnable, $"'{code}' is not a registered job.");
        }

        if (await store.HasActiveRunAsync(code, cancellationToken).ConfigureAwait(false))
        {
            return DomainError.Of(ModuleCode.PLT, JobErrors.NotRunnable, $"A run of '{code}' is already queued or running.");
        }

        var runId = Guid.CreateVersion7();
        var queuedAt = clock.Now;
        await store.InsertRunAsync(runId, code, "Manual", context.Actor.Id, cancellationToken).ConfigureAwait(false);
        try
        {
            var schedulerJobId = await scheduler.EnqueueAsync(runId, cancellationToken).ConfigureAwait(false);
            await store.SetSchedulerJobIdAsync(runId, schedulerJobId, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Any scheduler failure leaves the run marked Failed and is reported to the caller.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            await store.FinishAsync(runId, "Failed", $"The run could not be queued: {ex.GetType().Name}", CancellationToken.None).ConfigureAwait(false);
            return DomainError.Of(ModuleCode.PLT, JobErrors.NotRunnable, $"The run of '{code}' could not be queued; the scheduler is unavailable.");
        }

        return new JobRunResponse { RunId = runId, JobCode = code, Status = JobRunStatus.Queued, QueuedAt = queuedAt.ToString() };
    }
}

internal sealed class RunJobAuditor : ICommandAuditor<RunJob, JobRunResponse>
{
    public CommandAuditFacts Describe(RunJob command, Result<JobRunResponse>? result) => new()
    {
        ObjectRef = command.Request is null ? null : new ObjectRef(ModuleCode.PLT, "Job", command.Request.JobCode),
        Changes = result is { IsSuccess: true } ok ? [new AuditChange("job.run", null, JsonValue.Create(ok.Value.RunId.ToString("D")))] : [],
    };
}

// ---- plt.Job.stop ----

internal sealed record StopJob(JobStopRequest Request) : ICommand<JobStopResponse>;

internal sealed class StopJobValidator : AbstractValidator<StopJob>
{
    public StopJobValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.JobCode).Matches(JobInput.CodePattern()).When(c => c.Request is not null);
    }
}

internal sealed class StopJobHandler(JobCatalogue catalogue, JobStore store, IJobScheduler scheduler, RequestContext context) : ICommandHandler<StopJob, JobStopResponse>
{
    public async Task<Result<JobStopResponse>> HandleAsync(StopJob command, CancellationToken cancellationToken)
    {
        var code = command.Request.JobCode;
        if (catalogue.Find(code) is null)
        {
            return DomainError.Of(ModuleCode.PLT, JobErrors.NotRunnable, $"'{code}' is not a registered job.");
        }

        var unscheduled = await store.DisableScheduleAsync(code, context.Actor.Id, cancellationToken).ConfigureAwait(false);
        await scheduler.UnscheduleAsync(code, cancellationToken).ConfigureAwait(false);
        var (schedulerIds, running) = await store.CancelQueuedAsync(code, cancellationToken).ConfigureAwait(false);
        foreach (var id in schedulerIds.OfType<string>())
        {
            try
            {
                await scheduler.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Best effort: the run row is Cancelled, so a leftover scheduler job does nothing when it starts.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        // TODO(hardening): a run that already started is not interrupted (needs a cancellation flag the job polls); it is reported in runningRuns.
        return new JobStopResponse { JobCode = code, Unscheduled = unscheduled, CancelledRuns = schedulerIds.Count, RunningRuns = running };
    }
}

internal sealed class StopJobAuditor : ICommandAuditor<StopJob, JobStopResponse>
{
    public CommandAuditFacts Describe(StopJob command, Result<JobStopResponse>? result) => new()
    {
        ObjectRef = command.Request is null ? null : new ObjectRef(ModuleCode.PLT, "Job", command.Request.JobCode),
        Changes = result is { IsSuccess: true } ok
            ? [new AuditChange("job.cancelledRuns", null, JsonValue.Create(ok.Value.CancelledRuns)), new AuditChange("job.unscheduled", null, JsonValue.Create(ok.Value.Unscheduled))]
            : [],
    };
}

// ---- plt.Job.schedule ----

internal sealed record ScheduleJob(JobScheduleRequest Request) : ICommand<JobScheduleResponse>;

internal sealed class ScheduleJobValidator : AbstractValidator<ScheduleJob>
{
    public ScheduleJobValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.JobCode).Matches(JobInput.CodePattern()).When(c => c.Request is not null);
        RuleFor(c => c.Request.Cron).Must(JobInput.ValidCron).WithMessage("cron must have five fields (minute hour day-of-month month day-of-week).").When(c => c.Request is not null);
    }
}

internal sealed class ScheduleJobHandler(JobCatalogue catalogue, JobStore store, IJobScheduler scheduler, RequestContext context) : ICommandHandler<ScheduleJob, JobScheduleResponse>
{
    public async Task<Result<JobScheduleResponse>> HandleAsync(ScheduleJob command, CancellationToken cancellationToken)
    {
        var code = command.Request.JobCode;
        var cron = string.Join(' ', command.Request.Cron.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (catalogue.Find(code) is null)
        {
            return DomainError.Of(ModuleCode.PLT, JobErrors.NotRunnable, $"'{code}' is not a registered job.");
        }

        try
        {
            await scheduler.ScheduleAsync(code, cron, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, $"cron '{cron}' cannot be read: {ex.Message}");
        }

        await store.UpsertScheduleAsync(code, cron, enabled: true, context.Actor.Id, cancellationToken).ConfigureAwait(false);
        return new JobScheduleResponse { JobCode = code, Cron = cron, Enabled = true };
    }
}

internal sealed class ScheduleJobAuditor : ICommandAuditor<ScheduleJob, JobScheduleResponse>
{
    public CommandAuditFacts Describe(ScheduleJob command, Result<JobScheduleResponse>? result) => new()
    {
        ObjectRef = command.Request is null ? null : new ObjectRef(ModuleCode.PLT, "Job", command.Request.JobCode),
        Changes = result is { IsSuccess: true } ok ? [new AuditChange("job.cron", null, JsonValue.Create(ok.Value.Cron))] : [],
    };
}

/// <summary>REST facade of the job operations (BO-PLT-09): run, stop, schedule and history of the registered jobs. Administrators only.</summary>
[ApiController]
[Route("api/plt/v1")]
internal sealed class JobsController : ControllerBase
{
    /// <summary>plt.Job.run.</summary>
    [HttpPost("jobs/run")]
    [Authorize(Policy = JobPermissions.Run)]
    public async Task<IResult> RunAsync(
        [FromBody] JobRunRequest body, [FromServices] ICommandHandler<RunJob, JobRunResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new RunJob(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Job.stop.</summary>
    [HttpPost("jobs/stop")]
    [Authorize(Policy = JobPermissions.Stop)]
    public async Task<IResult> StopAsync(
        [FromBody] JobStopRequest body, [FromServices] ICommandHandler<StopJob, JobStopResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new StopJob(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Job.schedule.</summary>
    [HttpPost("jobs/schedule")]
    [Authorize(Policy = JobPermissions.Schedule)]
    public async Task<IResult> ScheduleAsync(
        [FromBody] JobScheduleRequest body, [FromServices] ICommandHandler<ScheduleJob, JobScheduleResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ScheduleJob(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Job.history: newest first.</summary>
    [HttpGet("jobs/history")]
    [Authorize(Policy = JobPermissions.History)]
    public async Task<IResult> HistoryAsync(
        [FromQuery] string? jobCode, [FromQuery] string? status, [FromQuery] string? cursor, [FromQuery] int? limit,
        [FromServices] JobStore store, CancellationToken cancellationToken) =>
        (await store.HistoryAsync(jobCode, status, cursor, limit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
