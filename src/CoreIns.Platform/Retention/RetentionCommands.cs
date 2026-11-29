using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Npgsql;

namespace CoreIns.Platform.Retention;

/// <summary>Error names of the retention catalogue and legal holds (PLT-ERR-*).</summary>
internal static class RetentionErrors
{
    public const string Held = "HELD";
    public const string TemplateInvalid = "TEMPLATE-INVALID";

    /// <summary>The approval type and authority type of a retention schedule change (maker-checker).</summary>
    public const string ScheduleType = "PLT.RETENTION_SCHEDULE";

    public static DomainError Of(string name, string detail) => DomainError.Of(ModuleCode.PLT, name, detail);

    public static DomainError Invalid(string detail) => DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, detail);

    public static DomainError NotFound(string what) => DomainError.Of(ModuleCode.PLT, PlatformErrors.NotFound, $"The {what} does not exist.");
}

internal static class RetentionSupport
{
    public static readonly Regex Period = new(@"^P(?=\d)(\d{1,3}Y)?(\d{1,4}M)?(\d{1,5}D)?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static string LegalEntityOf(RequestContext context) =>
        context.LegalEntity?.Value ?? throw new InvalidOperationException("The request context has no legal entity.");

    public static CommandAuditFacts Facts(ObjectRef? objectRef, params AuditChange[] changes) => new()
    {
        ObjectRef = objectRef,
        Changes = changes,
        BusinessKeys = BusinessKeys.Empty,
    };

    public static AuditChange Change(string field, string? before, string? after) =>
        new(field, before is null ? null : JsonValue.Create(before), after is null ? null : JsonValue.Create(after));

    public static ObjectRef HoldRef(Guid holdId) => new(ModuleCode.PLT, "LegalHold", holdId.ToString("D"));
}

// ---- plt.Retention.registerDataset -------------------------------------------------------------------------------

internal sealed record RegisterDataset(RetentionRegisterDatasetRequest Request) : ICommand<RetentionRegisterDatasetResponse>;

internal sealed class RegisterDatasetValidator : AbstractValidator<RegisterDataset>
{
    public RegisterDatasetValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Module).NotEmpty().Length(2, 8).When(c => c.Request is not null);
        RuleFor(c => c.Request.RecordClass).NotEmpty().MaximumLength(64).When(c => c.Request is not null);
        RuleFor(c => c.Request.Description).MaximumLength(512).When(c => c.Request is not null);
        RuleFor(c => c.Request.RcCode).MaximumLength(64).When(c => c.Request is not null);
        RuleFor(c => c.Request.Jurisdiction).MaximumLength(8).When(c => c.Request is not null);
    }
}

/// <summary>Registers a record class in the catalogue. The retention period stays empty and Unverified: it is set only through the approved schedule.</summary>
internal sealed class RegisterDatasetHandler(DbSession session, RequestContext context, IClock clock) : ICommandHandler<RegisterDataset, RetentionRegisterDatasetResponse>
{
    public async Task<Result<RetentionRegisterDatasetResponse>> HandleAsync(RegisterDataset command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var (row, created) = await RetentionStore.UpsertDatasetAsync(
            connection, session.Transaction,
            new DatasetRow
            {
                DatasetId = Guid.CreateVersion7(),
                LegalEntity = RetentionSupport.LegalEntityOf(context),
                Module = r.Module.Trim().ToUpperInvariant(),
                RecordClass = r.RecordClass.Trim().ToUpperInvariant(),
                Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim(),
                PersonalData = r.PersonalData,
                RcCode = string.IsNullOrWhiteSpace(r.RcCode) ? null : r.RcCode.Trim().ToUpperInvariant(),
                Jurisdiction = string.IsNullOrWhiteSpace(r.Jurisdiction) ? null : r.Jurisdiction.Trim().ToUpperInvariant(),
                LegalStatus = "Unverified",
                RegisteredBy = context.Actor.Id,
                RegisteredAt = clock.Now,
            },
            clock.Now, cancellationToken).ConfigureAwait(false);
        return new RetentionRegisterDatasetResponse { Dataset = row.ToView(), Created = created };
    }
}

internal sealed class RegisterDatasetAuditor : ICommandAuditor<RegisterDataset, RetentionRegisterDatasetResponse>
{
    public CommandAuditFacts Describe(RegisterDataset command, Result<RetentionRegisterDatasetResponse>? result) => result is { IsSuccess: true } ok
        ? RetentionSupport.Facts(
            new ObjectRef(ModuleCode.PLT, "RetentionDataset", ok.Value.Dataset.DatasetId.ToString("D")),
            RetentionSupport.Change("dataset", null, $"{ok.Value.Dataset.Module}.{ok.Value.Dataset.RecordClass}"))
        : new CommandAuditFacts();
}

// ---- plt.Retention.schedule --------------------------------------------------------------------------------------

internal sealed record ScheduleRetention(RetentionScheduleRequest Request) : ICommand<RetentionScheduleResponse>;

internal sealed class ScheduleRetentionValidator : AbstractValidator<ScheduleRetention>
{
    public ScheduleRetentionValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.RcCode).NotEmpty().MaximumLength(64).When(c => c.Request is not null);
        RuleFor(c => c.Request.Jurisdiction).NotEmpty().MaximumLength(8).When(c => c.Request is not null);
        RuleFor(c => c.Request.ProposedPeriod).Must(p => p is null || RetentionSupport.Period.IsMatch(p))
            .WithMessage("proposedPeriod must be an ISO-8601 duration of years, months and days, for example P10Y.").When(c => c.Request is not null);
        RuleFor(c => c.Request.LegalSource).MaximumLength(512).When(c => c.Request is not null);
        RuleFor(c => c.Request).Must(r => r.ApprovalRequestId is null || r.ProposedPeriod is not null)
            .WithMessage("An approved change must repeat the proposed period.").When(c => c.Request is not null);
    }
}

/// <summary>
/// <c>plt.Retention.schedule</c>: reads the schedule of a record category; with a proposed period it requests the maker-checker
/// approval (<c>PLT.RETENTION_SCHEDULE</c>) of exactly that content, and the same request repeated with the approved request id
/// records the period. The legal status stays Unverified: no period becomes purge-eligible here (D-REG-07).
/// </summary>
internal sealed class ScheduleRetentionHandler(DbSession session, RequestContext context, IClock clock, IPlatformApprovalService approvals)
    : ICommandHandler<ScheduleRetention, RetentionScheduleResponse>
{
    public async Task<Result<RetentionScheduleResponse>> HandleAsync(ScheduleRetention command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var rc = r.RcCode.Trim().ToUpperInvariant();
        var jurisdiction = r.Jurisdiction.Trim().ToUpperInvariant();
        var legalEntity = RetentionSupport.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var datasets = await RetentionStore.DatasetsOfAsync(connection, session.Transaction, legalEntity, rc, jurisdiction, cancellationToken).ConfigureAwait(false);
        if (r.ProposedPeriod is null)
        {
            return new RetentionScheduleResponse { Schedule = ScheduleView(rc, jurisdiction, datasets) };
        }

        if (datasets.Count == 0)
        {
            return RetentionErrors.NotFound("record category: no dataset is registered under it");
        }

        var hash = CanonicalJson.Hash(new JsonObject { ["rc"] = rc, ["j"] = jurisdiction, ["period"] = r.ProposedPeriod, ["source"] = r.LegalSource });
        var subject = new ObjectRef(ModuleCode.PLT, "RetentionSchedule", $"{rc}:{jurisdiction}");
        try
        {
            if (r.ApprovalRequestId is null)
            {
                var approval = await approvals.RequestAsync(
                    new ApprovalRequestRequest
                    {
                        Type = RetentionErrors.ScheduleType,
                        ObjectRef = subject,
                        PayloadHash = hash,
                        Authority = new ApprovalAuthority { Type = RetentionErrors.ScheduleType },
                        ReferralRole = "Platform.Admin",
                        Reason = $"Retention period {r.ProposedPeriod} for {rc} ({jurisdiction})",
                        Diff = System.Text.Json.JsonSerializer.SerializeToElement(new { rcCode = rc, jurisdiction, period = r.ProposedPeriod, legalSource = r.LegalSource }),
                    },
                    CommandOptions.New(), cancellationToken).ConfigureAwait(false);
                return new RetentionScheduleResponse
                {
                    Schedule = ScheduleView(rc, jurisdiction, datasets),
                    ChangeApprovalRequest = approval.Request.RequestId,
                };
            }

            var approvalId = r.ApprovalRequestId.Value.Value;
            var verified = await approvals.VerifyForExecutionAsync(
                new ApprovalVerifyForExecutionRequest { RequestId = approvalId, Hash = hash, Type = RetentionErrors.ScheduleType, ObjectRef = subject }, cancellationToken).ConfigureAwait(false);
            if (!verified.Ok)
            {
                return RetentionErrors.Of("APPROVAL-STALE", $"The schedule change is {verified.Status}; it needs an approval by a second administrator first.");
            }

            await RetentionStore.SetPeriodAsync(connection, session.Transaction, legalEntity, rc, jurisdiction, r.ProposedPeriod, r.LegalSource, clock.Now, cancellationToken).ConfigureAwait(false);
            var updated = await RetentionStore.DatasetsOfAsync(connection, session.Transaction, legalEntity, rc, jurisdiction, cancellationToken).ConfigureAwait(false);
            return new RetentionScheduleResponse { Schedule = ScheduleView(rc, jurisdiction, updated), ChangeApprovalRequest = approvalId };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }

    private static RetentionScheduleView ScheduleView(string rc, string jurisdiction, IReadOnlyList<DatasetRow> datasets) => new()
    {
        RcCode = rc,
        Jurisdiction = jurisdiction,
        RetentionPeriod = datasets.Select(d => d.RetentionPeriod).FirstOrDefault(p => p is not null),
        LegalStatus = datasets.Count > 0 && datasets.All(d => d.LegalStatus == "Verified") ? RetentionLegalStatus.Verified : RetentionLegalStatus.Unverified,
        Datasets = [.. datasets.Select(d => d.ToView())],
    };
}

internal sealed class ScheduleRetentionAuditor : ICommandAuditor<ScheduleRetention, RetentionScheduleResponse>
{
    public CommandAuditFacts Describe(ScheduleRetention command, Result<RetentionScheduleResponse>? result) => command.Request?.ProposedPeriod is { } period && result is { IsSuccess: true }
        ? RetentionSupport.Facts(
            new ObjectRef(ModuleCode.PLT, "RetentionSchedule", $"{command.Request.RcCode}:{command.Request.Jurisdiction}"),
            RetentionSupport.Change("retentionPeriod", null, command.Request.ApprovalRequestId is null ? $"{period}:PendingApproval" : period))
        : new CommandAuditFacts();
}

// ---- plt.LegalHold.apply / release -------------------------------------------------------------------------------

internal sealed record ApplyHold(LegalHoldApplyRequest Request) : ICommand<LegalHoldApplyResponse>;

internal sealed record ReleaseHold(LegalHoldReleaseRequest Request) : ICommand<LegalHoldReleaseResponse>;

internal sealed class ApplyHoldValidator : AbstractValidator<ApplyHold>
{
    public ApplyHoldValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(1024).When(c => c.Request is not null);
        RuleFor(c => c.Request.CaseReference).MaximumLength(128).When(c => c.Request is not null);
        RuleFor(c => c.Request).Must(r => (r.PartyId is not null) != (!string.IsNullOrWhiteSpace(r.ObjectType) && !string.IsNullOrWhiteSpace(r.ObjectId)))
            .WithMessage("Give either partyId, or objectType with objectId.").When(c => c.Request is not null);
    }
}

internal sealed class ApplyHoldHandler(DbSession session, RequestContext context, IClock clock) : ICommandHandler<ApplyHold, LegalHoldApplyResponse>
{
    public async Task<Result<LegalHoldApplyResponse>> HandleAsync(ApplyHold command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var row = new HoldRow
        {
            HoldId = Guid.CreateVersion7(),
            LegalEntity = RetentionSupport.LegalEntityOf(context),
            PartyId = r.PartyId?.Value,
            ObjectType = r.PartyId is null ? r.ObjectType!.Trim() : null,
            ObjectId = r.PartyId is null ? r.ObjectId!.Trim() : null,
            Reason = r.Reason.Trim(),
            CaseReference = string.IsNullOrWhiteSpace(r.CaseReference) ? null : r.CaseReference.Trim(),
            Status = "Active",
            AppliedBy = context.Actor.Id,
            AppliedAt = clock.Now,
        };
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await RetentionStore.InsertHoldAsync(connection, session.Transaction, row, cancellationToken).ConfigureAwait(false);
        context.Reason = row.Reason;
        return new LegalHoldApplyResponse { Hold = row.ToView() };
    }
}

internal sealed class ApplyHoldAuditor : ICommandAuditor<ApplyHold, LegalHoldApplyResponse>
{
    public CommandAuditFacts Describe(ApplyHold command, Result<LegalHoldApplyResponse>? result) => result is { IsSuccess: true } ok
        ? RetentionSupport.Facts(RetentionSupport.HoldRef(ok.Value.Hold.HoldId), RetentionSupport.Change("status", null, "Active"))
        : new CommandAuditFacts();
}

internal sealed class ReleaseHoldValidator : AbstractValidator<ReleaseHold>
{
    public ReleaseHoldValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(1024).When(c => c.Request is not null);
    }
}

internal sealed class ReleaseHoldHandler(DbSession session, RequestContext context, IClock clock) : ICommandHandler<ReleaseHold, LegalHoldReleaseResponse>
{
    public async Task<Result<LegalHoldReleaseResponse>> HandleAsync(ReleaseHold command, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var hold = await RetentionStore.FindHoldAsync(connection, session.Transaction, command.Request.HoldId, cancellationToken).ConfigureAwait(false);
        if (hold is null || hold.LegalEntity != RetentionSupport.LegalEntityOf(context))
        {
            return RetentionErrors.NotFound("legal hold");
        }

        var now = clock.Now;
        if (!await RetentionStore.TryReleaseHoldAsync(connection, session.Transaction, hold.HoldId, context.Actor.Id, command.Request.Reason.Trim(), now, cancellationToken).ConfigureAwait(false))
        {
            return RetentionErrors.Of("INVALID-TRANSITION", "The legal hold is already released.");
        }

        context.Reason = command.Request.Reason;
        return new LegalHoldReleaseResponse
        {
            Hold = (hold with { Status = "Released", ReleasedBy = context.Actor.Id, ReleasedAt = now, ReleaseReason = command.Request.Reason.Trim() }).ToView(),
        };
    }
}

internal sealed class ReleaseHoldAuditor : ICommandAuditor<ReleaseHold, LegalHoldReleaseResponse>
{
    public CommandAuditFacts Describe(ReleaseHold command, Result<LegalHoldReleaseResponse>? result) => result is { IsSuccess: true } && command.Request is not null
        ? RetentionSupport.Facts(RetentionSupport.HoldRef(command.Request.HoldId), RetentionSupport.Change("status", "Active", "Released"))
        : new CommandAuditFacts();
}

// ---- plt.Erasure.execute -----------------------------------------------------------------------------------------

internal sealed record ExecuteErasure(ErasureExecuteRequest Request) : ICommand<ErasureExecuteResponse>;

internal sealed class ExecuteErasureValidator : AbstractValidator<ExecuteErasure>
{
    public ExecuteErasureValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.ApprovedBy).NotEmpty().MaximumLength(200).When(c => c.Request is not null);
        RuleFor(c => c.Request.CaseId).NotEmpty().When(c => c.Request is not null);
    }
}

/// <summary>
/// <c>plt.Erasure.execute</c>: the one approved path to erase a data subject. It refuses when a legal hold covers the party
/// (PLT-ERR-HELD, recorded as a Held run), requires a case approver who is not the caller, and then asks every module participant;
/// each participant keeps restrict-only record classes (<see cref="DsarRetentionPolicy"/>). A dry run calls no participant.
/// TODO(hardening): a participant that throws leaves earlier modules erased and the run unrecorded; resume per module.
/// </summary>
internal sealed class ExecuteErasureHandler(
    DbSession session, RequestContext context, IClock clock, IEnumerable<IDsarParticipant> participants, NpgsqlDataSource dataSource, HoldQueries holds)
    : ICommandHandler<ExecuteErasure, ErasureExecuteResponse>
{
    public async Task<Result<ErasureExecuteResponse>> HandleAsync(ExecuteErasure command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        if (string.Equals(r.ApprovedBy.Trim(), context.Actor.Id, StringComparison.OrdinalIgnoreCase))
        {
            return RetentionErrors.Of("SOD", "The approver of the case must not be the person who executes the erasure.");
        }

        var legalEntity = RetentionSupport.LegalEntityOf(context);
        var started = clock.Now;
        var runId = Guid.CreateVersion7();
        var active = await holds.ActiveForPartyAsync(r.PartyId.Value, cancellationToken).ConfigureAwait(false);
        if (active.Count > 0)
        {
            // The command fails and its transaction rolls back, so the held attempt is written on its own connection.
            await using var own = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await RetentionStore.InsertRunAsync(
                own, null, new RunRow { RunId = runId, Status = "Held", DryRun = context.DryRun, CaseId = r.CaseId, StartedAt = started, TriggeredBy = context.Actor.Id }, legalEntity, cancellationToken)
                .ConfigureAwait(false);
            return RetentionErrors.Of(RetentionErrors.Held, $"The party is under {active.Count} active legal hold(s); erasure is refused until they are released.");
        }

        var subject = new SubjectRef(r.PartyId, r.KnownIdentifiers ?? new Dictionary<string, IReadOnlyList<string>>());
        var dsar = new DsarContext(r.CaseId, context.Actor.Id, r.ApprovedBy.Trim());
        var modules = new List<ErasureModuleOutcome>();
        foreach (var participant in participants.OrderBy(p => p.Module, StringComparer.Ordinal))
        {
            if (context.DryRun)
            {
                modules.Add(new ErasureModuleOutcome { Module = participant.Module, Outcomes = [] });
                continue;
            }

            var result = await participant.EraseAsync(subject, dsar, cancellationToken).ConfigureAwait(false);
            modules.Add(new ErasureModuleOutcome { Module = result.Module, Outcomes = [.. result.Outcomes.Select(Map)] });
        }

        var outcomes = modules.SelectMany(m => m.Outcomes).ToList();
        var run = new RunRow
        {
            RunId = runId,
            Status = context.DryRun ? "DryRun" : "Completed",
            DryRun = context.DryRun,
            CaseId = r.CaseId,
            StartedAt = started,
            Modules = modules.Count,
            Erased = Sum(outcomes, ErasureRecordKind.Erased),
            Anonymised = Sum(outcomes, ErasureRecordKind.Anonymised),
            Restricted = Sum(outcomes, ErasureRecordKind.Restricted),
            NotHeld = outcomes.Count(o => o.Kind == ErasureRecordKind.NotHeld),
            NotBuilt = outcomes.Count(o => o.Kind == ErasureRecordKind.NotBuilt),
            TriggeredBy = context.Actor.Id,
        };
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await RetentionStore.InsertRunAsync(connection, session.Transaction, run, legalEntity, cancellationToken).ConfigureAwait(false);
        return new ErasureExecuteResponse
        {
            RunId = runId,
            Status = context.DryRun ? ErasureExecuteResponse.StatusValue.DryRun : ErasureExecuteResponse.StatusValue.Completed,
            DryRun = context.DryRun,
            Modules = modules,
        };
    }

    internal static ErasureRecordOutcome Map(DsarRecordOutcome o) => new()
    {
        RecordClass = o.RecordClass,
        Kind = o.Kind switch
        {
            DsarOutcomeKind.Erased => ErasureRecordKind.Erased,
            DsarOutcomeKind.Anonymised => ErasureRecordKind.Anonymised,
            DsarOutcomeKind.Restricted => ErasureRecordKind.Restricted,
            DsarOutcomeKind.NotHeld => ErasureRecordKind.NotHeld,
            _ => ErasureRecordKind.NotBuilt,
        },
        RecordCount = o.RecordCount,
        Detail = o.Detail,
    };

    private static int Sum(List<ErasureRecordOutcome> outcomes, ErasureRecordKind kind) => outcomes.Where(o => o.Kind == kind).Sum(o => o.RecordCount ?? 0);
}

internal sealed class ExecuteErasureAuditor : ICommandAuditor<ExecuteErasure, ErasureExecuteResponse>
{
    public CommandAuditFacts Describe(ExecuteErasure command, Result<ErasureExecuteResponse>? result) => command.Request is null
        ? new CommandAuditFacts()
        : new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PLT, "Party", command.Request.PartyId.Value.ToString("D")),
            Changes = result is { IsSuccess: true } ok ? [RetentionSupport.Change("erasureRun", null, $"{ok.Value.RunId:D}:{ok.Value.Status}")] : [],
            BusinessKeys = BusinessKeys.Empty.With("partyId", command.Request.PartyId.Value.ToString("D", CultureInfo.InvariantCulture)),
        };
}

// ---- plt.Subject.export ------------------------------------------------------------------------------------------

internal sealed record ExportSubject(SubjectExportRequest Request) : ICommand<SubjectExportResponse>;

/// <summary>Collects the party's data from every module participant. Never stored by the idempotency layer (personal data).</summary>
internal sealed class ExportSubjectHandler(RequestContext context, IClock clock, IEnumerable<IDsarParticipant> participants) : ICommandHandler<ExportSubject, SubjectExportResponse>
{
    public async Task<Result<SubjectExportResponse>> HandleAsync(ExportSubject command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var subject = new SubjectRef(r.PartyId, r.KnownIdentifiers ?? new Dictionary<string, IReadOnlyList<string>>());
        var dsar = new DsarContext(r.CaseId ?? Guid.Empty, context.Actor.Id, null);
        var modules = new List<SubjectExportModule>();
        foreach (var participant in participants.OrderBy(p => p.Module, StringComparer.Ordinal))
        {
            var result = await participant.ExportAsync(subject, dsar, cancellationToken).ConfigureAwait(false);
            modules.Add(new SubjectExportModule { Module = result.Module, Outcomes = [.. result.Outcomes.Select(ExecuteErasureHandler.Map)], Payload = result.ExportPayload });
        }

        return new SubjectExportResponse { PartyId = r.PartyId, GeneratedAt = clock.Now, Modules = modules };
    }
}

internal sealed class ExportSubjectAuditor : ICommandAuditor<ExportSubject, SubjectExportResponse>
{
    public CommandAuditFacts Describe(ExportSubject command, Result<SubjectExportResponse>? result) => command.Request is null
        ? new CommandAuditFacts()
        : new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PLT, "Party", command.Request.PartyId.Value.ToString("D")),
            BusinessKeys = BusinessKeys.Empty.With("partyId", command.Request.PartyId.Value.ToString("D", CultureInfo.InvariantCulture)),
        };
}

// ---- plt.Ror.export ----------------------------------------------------------------------------------------------

internal sealed record ExportRor(RorExportRequest Request) : ICommand<RorExportResponse>;

internal sealed class ExportRorHandler : ICommandHandler<ExportRor, RorExportResponse>
{
    private static readonly Regex Template = new(@"^B_\d{2}\.\d{2}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public Task<Result<RorExportResponse>> HandleAsync(ExportRor command, CancellationToken cancellationToken)
    {
        var code = command.Request.TemplateCode.Trim().ToUpperInvariant();
        // TODO(hardening): the register holds no ICT third-party arrangements yet and the EBA template layouts are Unverified; this
        // returns the validated template with no rows rather than inventing data.
        return Task.FromResult<Result<RorExportResponse>>(Template.IsMatch(code)
            ? new RorExportResponse { TemplateCode = code, LegalStatus = RetentionLegalStatus.Unverified, RowCount = 0 }
            : RetentionErrors.Of(RetentionErrors.TemplateInvalid, $"{code} is not a register-of-information template code (expected B_nn.nn)."));
    }
}

internal sealed class ExportRorValidator : AbstractValidator<ExportRor>
{
    public ExportRorValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.TemplateCode).NotEmpty().MaximumLength(16).When(c => c.Request is not null);
    }
}
