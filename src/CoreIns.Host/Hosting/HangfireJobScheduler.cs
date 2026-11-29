using CoreIns.Platform.Jobs;
using Hangfire;

namespace CoreIns.Host.Hosting;

/// <summary>The <see cref="IJobScheduler"/> over Hangfire: manual runs are fire-and-forget jobs, schedules are recurring jobs <c>plt:&lt;code&gt;</c> (UTC).</summary>
internal sealed class HangfireJobScheduler(IBackgroundJobClient client, IRecurringJobManager recurring) : IJobScheduler
{
    private static string RecurringId(string jobCode) => "plt:" + jobCode;

    public Task<string> EnqueueAsync(Guid runId, CancellationToken cancellationToken) =>
        Task.FromResult(client.Enqueue<JobRunner>(runner => runner.ExecuteAsync(runId, CancellationToken.None)));

    public Task ScheduleAsync(string jobCode, string cron, CancellationToken cancellationToken)
    {
        try
        {
            recurring.AddOrUpdate<JobRunner>(
                RecurringId(jobCode), runner => runner.ExecuteScheduledAsync(jobCode, CancellationToken.None), cron, new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        }
        catch (FormatException ex)
        {
            throw new ArgumentException(ex.Message, nameof(cron), ex);
        }

        return Task.CompletedTask;
    }

    public Task UnscheduleAsync(string jobCode, CancellationToken cancellationToken)
    {
        recurring.RemoveIfExists(RecurringId(jobCode));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string schedulerJobId, CancellationToken cancellationToken)
    {
        client.Delete(schedulerJobId);
        return Task.CompletedTask;
    }
}
