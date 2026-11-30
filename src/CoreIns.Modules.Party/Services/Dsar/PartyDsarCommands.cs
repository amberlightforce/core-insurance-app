using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Modules.Party.Domain;
using CoreIns.Modules.Party.Persistence;
using CoreIns.Modules.Party.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using DsarRecordOutcome = CoreIns.Modules.Party.Contracts.Api.DsarRecordOutcome;
using SkDsarRecordOutcome = CoreIns.SharedKernel.Dsar.DsarRecordOutcome;

namespace CoreIns.Modules.Party.Services.Dsar;

/// <summary><c>pty.Dsar.export</c>: the party data package of a subject, for the CMP fan-out and the DPO (BO-PTY-14).</summary>
internal sealed record DsarExport(DsarExportRequest Request) : ICommand<DsarExportResponse>;

/// <summary><c>pty.Dsar.evaluateErasure</c>: dry run evaluates, otherwise the erasure is carried out (anonymise what may go, restrict the rest).</summary>
internal sealed record DsarEvaluateErasure(DsarEvaluateErasureRequest Request) : ICommand<DsarEvaluateErasureResponse>;

/// <summary><c>pty.Dsar.restrict</c>: restricts every record class the party holds (one <c>pty.dsar_restriction</c> row per class).</summary>
internal sealed record DsarRestrict(DsarRestrictRequest Request) : ICommand<DsarRestrictResponse>;

/// <summary><c>pty.Dsar.liftRestriction</c>: lifts the restrictions, except those held under a retention obligation.</summary>
internal sealed record DsarLiftRestriction(DsarLiftRestrictionRequest Request) : ICommand<DsarLiftRestrictionResponse>;

/// <summary>Shared pieces of the PTY DSAR routes: subject check, case context, outcome mapping (route == participant).</summary>
internal static class PartyDsarRoutes
{
    /// <summary>The PTY participant by module key: the host may wrap it (hold-aware decorator), so never match on the concrete type.</summary>
    public static IDsarParticipant Participant(IEnumerable<IDsarParticipant> participants) =>
        participants.Single(p => string.Equals(p.Module, "PTY", StringComparison.Ordinal));

    public static async Task<Result<PartyId>> SubjectAsync(Guid party, PartyDbContext db, PartyProtection protection, RequestContext context, CancellationToken cancellationToken)
    {
        if (party == Guid.Empty)
        {
            return DomainError.Of(ModuleCode.PTY, "VALIDATION", "party is required.");
        }

        var id = new PartyId(party);
        var legalEntity = protection.Current(context);
        var exists = await db.Parties.AsNoTracking().AnyAsync(p => p.PartyId == id && p.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        return exists ? id : DomainError.Of(ModuleCode.PTY, "NOT-FOUND", "The party does not exist.");
    }

    public static DsarContext CaseContext(Guid? requestId, RequestContext context) =>
        new(requestId is { } id && id != Guid.Empty ? id : Guid.NewGuid(), context.Actor.ToString(), null);

    public static DsarRecordOutcome ToContract(SkDsarRecordOutcome outcome, bool exported = false) => new()
    {
        RecordClass = outcome.RecordClass,
        Outcome = exported && outcome.Detail == "EXPORTED" ? DsarRecordOutcome.OutcomeValue.Exported : outcome.Kind switch
        {
            DsarOutcomeKind.Erased => DsarRecordOutcome.OutcomeValue.Erased,
            DsarOutcomeKind.Anonymised => DsarRecordOutcome.OutcomeValue.Anonymised,
            DsarOutcomeKind.Restricted => DsarRecordOutcome.OutcomeValue.Restricted,
            _ => DsarRecordOutcome.OutcomeValue.NotHeld,
        },
        RecordCount = outcome.RecordCount,
        LegalBasis = outcome.LegalBasis,
        RetentionEnd = outcome.RetentionEnd,
        // The retention basis is the obligation that blocks the erasure (F-404: the period itself is unanswered).
        ObligationReference = outcome.Kind == DsarOutcomeKind.Restricted ? outcome.LegalBasis : null,
        Detail = outcome.Detail,
    };

    public static IReadOnlyList<DsarRecordOutcome> ToContract(IEnumerable<SkDsarRecordOutcome> outcomes, bool exported = false) =>
        [.. outcomes.Select(o => ToContract(o, exported))];
}

internal sealed class DsarExportHandler(IEnumerable<IDsarParticipant> participants, PartyDbContext db, PartyProtection protection, RequestContext context)
    : ICommandHandler<DsarExport, DsarExportResponse>
{
    public async Task<Result<DsarExportResponse>> HandleAsync(DsarExport command, CancellationToken cancellationToken)
    {
        var subject = await PartyDsarRoutes.SubjectAsync(command.Request.Party, db, protection, context, cancellationToken).ConfigureAwait(false);
        if (subject.IsFailure)
        {
            return subject.Error;
        }

        var result = await PartyDsarRoutes.Participant(participants)
            .ExportAsync(SubjectRef.ForParty(subject.Value), PartyDsarRoutes.CaseContext(command.Request.RequestId, context), cancellationToken).ConfigureAwait(false);
        var outcomes = PartyDsarRoutes.ToContract(result.Outcomes, exported: true);
        return new DsarExportResponse
        {
            Outcome = outcomes.Any(o => o.Outcome == DsarRecordOutcome.OutcomeValue.Exported) ? DsarExportResponse.OutcomeValue.Exported : DsarExportResponse.OutcomeValue.NotHeld,
            // TODO(hardening): store the package as a DOC file and return its reference; today it is returned inline.
            FileRef = null,
            Outcomes = outcomes,
            ExportPayload = result.ExportPayload is null ? null : JsonDocument.Parse(result.ExportPayload).RootElement.Clone(),
        };
    }
}

internal sealed class DsarEvaluateErasureHandler(
    IEnumerable<IDsarParticipant> participants, PartyDsarWork work, PartyDbContext db, PartyProtection protection, RequestContext context)
    : ICommandHandler<DsarEvaluateErasure, DsarEvaluateErasureResponse>
{
    public async Task<Result<DsarEvaluateErasureResponse>> HandleAsync(DsarEvaluateErasure command, CancellationToken cancellationToken)
    {
        var subject = await PartyDsarRoutes.SubjectAsync(command.Request.Party, db, protection, context, cancellationToken).ConfigureAwait(false);
        if (subject.IsFailure)
        {
            return subject.Error;
        }

        var reference = SubjectRef.ForParty(subject.Value);
        var result = context.DryRun
            ? await work.EvaluateErasureAsync(reference, cancellationToken).ConfigureAwait(false)
            : await PartyDsarRoutes.Participant(participants).EraseAsync(reference, PartyDsarRoutes.CaseContext(command.Request.RequestId, context), cancellationToken).ConfigureAwait(false);
        return new DsarEvaluateErasureResponse
        {
            DryRun = context.DryRun,
            Erased = PartyDsarRoutes.ToContract(result.Outcomes.Where(o => o.Kind is DsarOutcomeKind.Erased or DsarOutcomeKind.Anonymised)),
            Restricted = PartyDsarRoutes.ToContract(result.Outcomes.Where(o => o.Kind == DsarOutcomeKind.Restricted)),
            NotHeld = PartyDsarRoutes.ToContract(result.Outcomes.Where(o => o.Kind is DsarOutcomeKind.NotHeld or DsarOutcomeKind.NotBuilt)),
        };
    }
}

internal sealed class DsarRestrictHandler(IEnumerable<IDsarParticipant> participants, PartyDbContext db, PartyProtection protection, RequestContext context)
    : ICommandHandler<DsarRestrict, DsarRestrictResponse>
{
    public async Task<Result<DsarRestrictResponse>> HandleAsync(DsarRestrict command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var subject = await PartyDsarRoutes.SubjectAsync(request.Party, db, protection, context, cancellationToken).ConfigureAwait(false);
        if (subject.IsFailure)
        {
            return subject.Error;
        }

        DateOnly? end = null;
        if (request.RetentionEnd is { } text)
        {
            if (!DateOnly.TryParseExact(text.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return DomainError.Of(ModuleCode.PTY, "VALIDATION", "retentionEnd must be a date (yyyy-MM-dd).");
            }

            end = parsed;
        }

        var result = await PartyDsarRoutes.Participant(participants).RestrictAsync(
            SubjectRef.ForParty(subject.Value), string.IsNullOrWhiteSpace(request.Reason) ? "DSAR_RESTRICTION" : request.Reason.Trim(), request.LegalBasis?.Trim() ?? string.Empty, end, cancellationToken)
            .ConfigureAwait(false);
        var outcomes = PartyDsarRoutes.ToContract(result.Outcomes);
        return new DsarRestrictResponse
        {
            Status = outcomes.Any(o => o.Outcome == DsarRecordOutcome.OutcomeValue.Restricted) ? DsarRestrictResponse.StatusValue.Restricted : DsarRestrictResponse.StatusValue.NotHeld,
            Outcomes = outcomes,
        };
    }
}

internal sealed class DsarLiftRestrictionHandler(PartyDsarWork work, PartyDbContext db, PartyProtection protection, RequestContext context, IClock clock)
    : ICommandHandler<DsarLiftRestriction, DsarLiftRestrictionResponse>
{
    public async Task<Result<DsarLiftRestrictionResponse>> HandleAsync(DsarLiftRestriction command, CancellationToken cancellationToken)
    {
        var subject = await PartyDsarRoutes.SubjectAsync(command.Request.Party, db, protection, context, cancellationToken).ConfigureAwait(false);
        if (subject.IsFailure)
        {
            return subject.Error;
        }

        var today = DateOnly.FromDateTime(clock.Now.ToDateTimeOffset().UtcDateTime);
        var (lifted, retained) = await work.LiftRestrictionAsync(SubjectRef.ForParty(subject.Value), today, cancellationToken).ConfigureAwait(false);
        return new DsarLiftRestrictionResponse
        {
            Outcome = lifted.Count > 0 ? DsarLiftRestrictionResponse.OutcomeValue.Lifted : DsarLiftRestrictionResponse.OutcomeValue.NotRestricted,
            LiftedClasses = lifted,
            RetainedClasses = retained,
            // TODO(hardening): confirmation letter as a DOC file reference.
            FileRef = null,
        };
    }
}
