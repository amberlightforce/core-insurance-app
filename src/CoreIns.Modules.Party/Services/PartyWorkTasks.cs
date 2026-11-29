using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CoreIns.Modules.Party.Services;

/// <summary>
/// Raises follow-up tasks of life events and account restructuring in the Work queue through <c>wrk.Activity.create</c> (BO-PTY-13).
/// Idempotent on (pattern, subject). The PTY row is the system of record: a missing or failing Work service is logged and returns null, it never
/// undoes the request. TODO(hardening): retry a failed raise from a sweeper instead of only logging it.
/// </summary>
internal sealed partial class PartyWorkTasks(IServiceProvider services, ILogger<PartyWorkTasks> logger)
{
    /// <summary>A life event was started and needs a back-office follow-up.</summary>
    public const string LifeEventPattern = "WRK-PTY-LIFE-EVENT";

    /// <summary>Policies must be re-pointed to another account (executed with <c>pol.PolicyMove.execute</c>).</summary>
    public const string PolicyMovePattern = "WRK-PTY-POLICY-MOVE";

    /// <summary>Returns the activity number, or null when the task could not be raised.</summary>
    public async Task<string?> RaiseAsync(string pattern, ObjectRef subject, string causeRef, CancellationToken cancellationToken)
    {
        var work = services.GetService<IWorkActivityService>();
        if (work is null)
        {
            LogUnavailable(logger, pattern, causeRef);
            return null;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{pattern}|{subject.Id}"));
        var key = IdempotencyKey.From(new Guid(hash.AsSpan(0, 16)));
        try
        {
            var created = await work.CreateAsync(
                new ActivityCreateRequest { PatternCode = pattern, PrimaryObject = subject, RaisingModule = ModuleCode.PTY, CauseRef = causeRef },
                new CommandOptions(key),
                cancellationToken).ConfigureAwait(false);
            return created.Number;
        }
        catch (DomainException ex) when (ex.Error.Code.ToString().EndsWith("DUPLICATE", StringComparison.Ordinal))
        {
            return null; // already open
        }
#pragma warning disable CA1031 // The request is already stored; staff can still find it through the party or account.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, pattern, causeRef);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Work service is not available; the task {Pattern} for {Cause} was not raised.")]
    private static partial void LogUnavailable(ILogger logger, string pattern, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Raising the task {Pattern} for {Cause} failed; the request stands.")]
    private static partial void LogFailed(ILogger logger, Exception exception, string pattern, string cause);
}
