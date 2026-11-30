using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CoreIns.Modules.Claims.Commands.Conversations;

/// <summary>Views and the WRK hand-over of claim diary entries (BO-CLM-12).</summary>
internal sealed partial class DiarySupport(
    ClaimsDbContext db, IClock clock, ClaimProtection protection, IServiceProvider services, Microsoft.Extensions.Options.IOptions<ClaimsOptions> options, ILogger<DiarySupport> logger)
{
    /// <summary>The WRK pattern that carries a diary entry (seeded by WRK, raising module CLM).</summary>
    public const string Pattern = "WRK-CLM-DIARY";

    public async Task<DiaryEntryView> ViewAsync(DiaryEntryRow row, bool hideNote, CancellationToken cancellationToken)
    {
        string? note = null;
        if (!hideNote && row.NoteEncrypted is { } envelope)
        {
            note = await protection.DecryptAsync(row.LegalEntityId, ClaimProtection.DiaryNoteField, row.DiaryId, envelope, cancellationToken).ConfigureAwait(false);
        }

        return new DiaryEntryView
        {
            DiaryId = row.DiaryId,
            ClaimId = row.ClaimId,
            DueDate = row.DueDate,
            Assignee = row.Assignee,
            Title = row.Title,
            Note = note,
            Status = row.Status == DiaryEntryRow.Done ? DiaryEntryView.StatusValue.Done : DiaryEntryView.StatusValue.Open,
            ActivityId = row.ActivityId is { } activity ? ActivityId.From(activity) : null,
            CompletedAt = row.CompletedAt,
            CreatedAt = row.CreatedAt,
            CreatedBy = row.CreatedBy,
        };
    }

    public Task<bool> IsRestrictedAsync(PartyId insured, CancellationToken cancellationToken) =>
        db.Set<DsarRestrictionRow>().AnyAsync(d => d.SubjectPartyId == insured && d.RecordClass == DsarRetentionPolicy.ClaimFile, cancellationToken);

    private static IdempotencyKey KeyOf(string purpose, Guid id)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"clm-diary|{purpose}|{id:D}"));
        return IdempotencyKey.From(new Guid(hash.AsSpan(0, 16)));
    }

    /// <summary>
    /// Raises the WRK task of the entry: the due date becomes the task's SLA target (end of the due day in the legal entity's zone), the assignee
    /// is offered as the suggested assignee. Idempotent per entry. A missing or failing Work service leaves the entry without a task (logged).
    /// TODO(hardening): retry a missing task from a sweeper.
    /// </summary>
    public async Task<Guid?> RaiseTaskAsync(DiaryEntryRow row, CancellationToken cancellationToken)
    {
        if (services.GetService<IWorkActivityService>() is not { } work)
        {
            LogUnavailable(logger, row.DiaryId);
            return null;
        }

        var dueEnd = TimeZoneInfo.ConvertTimeToUtc(row.DueDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), options.Value.Zone);
        var minutes = (int)Math.Clamp((dueEnd.Ticks - clock.Now.ToUtcDateTime().Ticks) / TimeSpan.TicksPerMinute, 1L, 365L * 24 * 60 - 1440);
        try
        {
            var created = await work.CreateAsync(
                new ActivityCreateRequest
                {
                    PatternCode = Pattern,
                    PrimaryObject = new ObjectRef(ModuleCode.CLM, "Claim", row.ClaimId.Value.ToString("D")),
                    RaisingModule = ModuleCode.CLM,
                    CauseRef = $"diary:{row.DiaryId:D}",
                    SuggestedAssignee = row.Assignee,
                    Overrides = JsonSerializer.SerializeToElement(new { targetMinutes = minutes, escalationMinutes = minutes + 1440 }),
                },
                new CommandOptions(KeyOf("create", row.DiaryId)),
                cancellationToken).ConfigureAwait(false);
            return created.ActivityId.Value;
        }
        catch (DomainException ex)
        {
            LogFailed(logger, ex, row.DiaryId);
            return null;
        }
    }

    /// <summary>Completes the entry's WRK task; a refusal (for example the actor is not the assignee) is logged and does not stop the diary.</summary>
    public async Task CompleteTaskAsync(DiaryEntryRow row, CancellationToken cancellationToken)
    {
        if (row.ActivityId is not { } activity || services.GetService<IWorkActivityService>() is not { } work)
        {
            return;
        }

        try
        {
            await work.CompleteAsync(new ActivityCompleteRequest { Id = activity }, new CommandOptions(KeyOf("complete", row.DiaryId)), cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            LogFailed(logger, ex, row.DiaryId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Work service is not available; diary entry {DiaryId} has no task.")]
    private static partial void LogUnavailable(ILogger logger, Guid diaryId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The work task of diary entry {DiaryId} could not be raised or completed.")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid diaryId);
}

/// <summary><c>clm.Diary.create</c>.</summary>
internal sealed record CreateDiaryEntry(DiaryCreateRequest Request) : ICommand<DiaryCreateResponse>;

internal sealed class CreateDiaryEntryValidator : AbstractValidator<CreateDiaryEntry>
{
    public CreateDiaryEntryValidator()
    {
        RuleFor(c => c.Request.Title).NotEmpty().MaximumLength(200);
        RuleFor(c => c.Request.Note).MaximumLength(2000);
        RuleFor(c => c.Request.Assignee).MaximumLength(128);
    }
}

/// <summary>
/// Creates a diary entry on a claim (REQ-CLM-181..184): due date (today or later), optional assignee, title, and a note stored encrypted. The entry
/// is carried by a WRK task of pattern <c>WRK-CLM-DIARY</c> so it shows in the assignee's task list.
/// </summary>
internal sealed class CreateDiaryEntryHandler(
    ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection, DiarySupport support, Microsoft.Extensions.Options.IOptions<ClaimsOptions> options)
    : ICommandHandler<CreateDiaryEntry, DiaryCreateResponse>
{
    public async Task<Result<DiaryCreateResponse>> HandleAsync(CreateDiaryEntry command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var legalEntity = protection.Current(context);
        var claim = await ClaimSupport.LoadAsync(db, legalEntity, request.ClaimId, cancellationToken).ConfigureAwait(false);
        if (claim is null || claim.Status == ClaimStates.Draft)
        {
            return ClaimSupport.NotFound("claim");
        }

        if (request.DueDate.Value < options.Value.DateOf(clock.Now).Value)
        {
            return DomainError.Of(ModuleCode.CLM, "DIARY-STATE", "The due date cannot be in the past.");
        }

        var now = clock.Now;
        var row = new DiaryEntryRow
        {
            DiaryId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            Jurisdiction = claim.Jurisdiction,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            ClaimId = claim.ClaimId,
            DueDate = request.DueDate,
            Assignee = string.IsNullOrWhiteSpace(request.Assignee) ? null : request.Assignee.Trim(),
            Title = request.Title.Trim(),
            UpdatedAt = now,
        };
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            row.NoteEncrypted = await protection.EncryptAsync(legalEntity, ClaimProtection.DiaryNoteField, row.DiaryId, request.Note, cancellationToken).ConfigureAwait(false);
        }

        row.ActivityId = await support.RaiseTaskAsync(row, cancellationToken).ConfigureAwait(false);
        db.DiaryEntries.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DiaryCreateResponse { Entry = await support.ViewAsync(row, hideNote: false, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class CreateDiaryEntryAuditor : ICommandAuditor<CreateDiaryEntry, DiaryCreateResponse>
{
    public CommandAuditFacts Describe(CreateDiaryEntry command, Result<DiaryCreateResponse>? result) =>
        result is { IsSuccess: true } ok
            ? new CommandAuditFacts
            {
                ObjectRef = new ObjectRef(ModuleCode.CLM, "DiaryEntry", ok.Value.Entry.DiaryId.ToString("D")),
                BusinessKeys = BusinessKeys.Empty.With("claimId", ok.Value.Entry.ClaimId.Value.ToString()).With("diaryId", ok.Value.Entry.DiaryId.ToString("D")),
                Changes = AuditDiff.Compute(null, new { dueDate = ok.Value.Entry.DueDate.ToString(), assignee = ok.Value.Entry.Assignee }),
            }
            : new CommandAuditFacts
            {
                ObjectRef = ObjectRef.For(ModuleCode.CLM, "Claim", command.Request.ClaimId),
                BusinessKeys = BusinessKeys.Empty.With("claimId", command.Request.ClaimId.Value.ToString()),
            };
}

/// <summary><c>clm.Diary.complete</c>.</summary>
internal sealed record CompleteDiaryEntry(DiaryCompleteRequest Request) : ICommand<DiaryCompleteResponse>;

/// <summary>Marks an entry done and completes its WRK task. Completing a done entry returns it unchanged.</summary>
internal sealed class CompleteDiaryEntryHandler(ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection, DiarySupport support)
    : ICommandHandler<CompleteDiaryEntry, DiaryCompleteResponse>
{
    public async Task<Result<DiaryCompleteResponse>> HandleAsync(CompleteDiaryEntry command, CancellationToken cancellationToken)
    {
        var legalEntity = protection.Current(context);
        var row = await db.DiaryEntries.SingleOrDefaultAsync(d => d.DiaryId == command.Request.DiaryId && d.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ClaimSupport.NotFound("diary entry");
        }

        if (row.Status == DiaryEntryRow.Open)
        {
            var now = clock.Now;
            row.Status = DiaryEntryRow.Done;
            row.CompletedAt = now;
            row.UpdatedAt = now;
            row.RecordVersion++;
            await support.CompleteTaskAsync(row, cancellationToken).ConfigureAwait(false);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return DomainError.Of(ModuleCode.CLM, "DIARY-STATE", "The entry changed meanwhile.");
            }
        }

        return new DiaryCompleteResponse { Entry = await support.ViewAsync(row, hideNote: false, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class CompleteDiaryEntryAuditor : ICommandAuditor<CompleteDiaryEntry, DiaryCompleteResponse>
{
    public CommandAuditFacts Describe(CompleteDiaryEntry command, Result<DiaryCompleteResponse>? result) =>
        new()
        {
            ObjectRef = new ObjectRef(ModuleCode.CLM, "DiaryEntry", command.Request.DiaryId.ToString("D")),
            BusinessKeys = BusinessKeys.Empty.With("diaryId", command.Request.DiaryId.ToString("D")),
        };
}
