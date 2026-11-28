using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CoreIns.Modules.Compliance.Complaints;

/// <summary>
/// Raises the complaint tasks in the CMP-OPS queue through <c>wrk.Activity.create</c> (patterns of BO-WRK-04).
/// Idempotent per complaint and pattern; an already-open activity counts as raised. A missing or failing Work service is
/// logged and never blocks the complaint. TODO(hardening): retry a failed raise from a sweeper instead of only logging it.
/// </summary>
internal sealed partial class ComplaintWorkTasks(IServiceProvider services, ILogger<ComplaintWorkTasks> logger)
{
    public const string MissingRulePattern = "WRK-CMP-MISSING-RULE";
    public const string EscalatedPattern = "WRK-CMP-COMPLAINT-ESCALATED";

    public Task RaiseMissingRuleAsync(ComplaintId id, CancellationToken ct) => RaiseAsync(MissingRulePattern, id, "no-clock-rule", ct);

    public Task RaiseEscalatedAsync(ComplaintId id, CancellationToken ct) => RaiseAsync(EscalatedPattern, id, "escalated", ct);

    private async Task RaiseAsync(string pattern, ComplaintId id, string cause, CancellationToken ct)
    {
        var work = services.GetService<IWorkActivityService>();
        if (work is null)
        {
            LogUnavailable(logger, pattern);
            return;
        }

        var primary = new ObjectRef(ModuleCode.CMP, "Complaint", id.Value.ToString("D"));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{pattern}|{primary}|{cause}"));
        try
        {
            await work.CreateAsync(
                new ActivityCreateRequest { PatternCode = pattern, PrimaryObject = primary, RaisingModule = ModuleCode.CMP, CauseRef = cause },
                new CommandOptions(IdempotencyKey.From(new Guid(hash.AsSpan(0, 16)))),
                ct).ConfigureAwait(false);
        }
        catch (DomainException ex) when (ex.Error.Code.ToString().EndsWith("DUPLICATE", StringComparison.Ordinal))
        {
            // already open: nothing to add
        }
#pragma warning disable CA1031 // The complaint is already saved; the flag on it remains for staff.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, pattern);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Work service is not available; task {Pattern} was not raised.")]
    private static partial void LogUnavailable(ILogger logger, string pattern);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Raising the task {Pattern} failed; the complaint stays flagged.")]
    private static partial void LogFailed(ILogger logger, Exception exception, string pattern);
}
