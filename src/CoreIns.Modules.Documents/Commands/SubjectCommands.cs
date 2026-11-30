using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Documents.Commands;

/// <summary><c>doc.Subject.export</c> (BO-DOC-11): the DOC data package of a party (read only).</summary>
internal sealed record ExportSubject(SubjectExportRequest Request) : ICommand<SubjectExportResponse>;

/// <summary><c>doc.Subject.restrict</c> (BO-DOC-11): restricts the party's documents, deliveries and delivery proof.</summary>
internal sealed record RestrictSubject(SubjectRestrictRequest Request) : ICommand<SubjectRestrictResponse>;

/// <summary><c>doc.Subject.erase</c> (BO-DOC-11): DOC records are statutory, so erase restricts them (tombstone, never a delete).</summary>
internal sealed record EraseSubject(SubjectEraseRequest Request) : ICommand<SubjectEraseResponse>;

/// <summary>Shared mapping of the subject-rights routes onto the DOC participant (route == engine).</summary>
internal static class SubjectSupport
{
    /// <summary>The DOC participant by module key: the host may wrap it (hold-aware decorator), so never match on the concrete type.</summary>
    public static IDsarParticipant Participant(IEnumerable<IDsarParticipant> participants) =>
        participants.Single(p => string.Equals(p.Module, "DOC", StringComparison.Ordinal));

    public static DomainError Invalid(string detail) => DomainError.Of(ModuleCode.DOC, "SUBJECT-INVALID", detail);

    public static bool TryParty(PartyId partyId, out PartyId party)
    {
        party = partyId;
        return partyId.Value != Guid.Empty;
    }

    public static DsarContext Context(SubjectScope? scope, RequestContext context) =>
        new(scope?.CaseId is { } c && c != Guid.Empty ? c : Guid.NewGuid(), context.Actor.ToString(), scope?.ApprovedBy);

    public static IReadOnlyList<SubjectOutcome> Outcomes(DsarModuleResult result) =>
        result.Outcomes.Select(o => new SubjectOutcome
        {
            RecordClass = o.RecordClass,
            Kind = Enum.Parse<SubjectOutcome.KindValue>(o.Kind.ToString(), true),
            RecordCount = o.RecordCount,
            LegalBasis = o.LegalBasis,
            RetentionEnd = o.RetentionEnd,
            Detail = o.Detail,
        }).ToList();
}

internal sealed class ExportSubjectHandler(IEnumerable<IDsarParticipant> participants, RequestContext context) : ICommandHandler<ExportSubject, SubjectExportResponse>
{
    public async Task<Result<SubjectExportResponse>> HandleAsync(ExportSubject command, CancellationToken cancellationToken)
    {
        if (!SubjectSupport.TryParty(command.Request.PartyId, out var party))
        {
            return SubjectSupport.Invalid("partyId is required.");
        }

        var result = await SubjectSupport.Participant(participants)
            .ExportAsync(SubjectRef.ForParty(party), SubjectSupport.Context(command.Request.Scope, context), cancellationToken).ConfigureAwait(false);
        return new SubjectExportResponse { Module = result.Module, Outcomes = SubjectSupport.Outcomes(result), ExportPayload = result.ExportPayload };
    }
}

internal sealed class RestrictSubjectHandler(IEnumerable<IDsarParticipant> participants) : ICommandHandler<RestrictSubject, SubjectRestrictResponse>
{
    public async Task<Result<SubjectRestrictResponse>> HandleAsync(RestrictSubject command, CancellationToken cancellationToken)
    {
        if (!SubjectSupport.TryParty(command.Request.PartyId, out var party))
        {
            return SubjectSupport.Invalid("partyId is required.");
        }

        var scope = command.Request.Scope;
        DateOnly? end = scope?.RetentionEnd?.Value;

        // The participant keeps the legal basis it is given; DOC records fall under Art. 17(3)(b), so an empty basis is replaced there.
        var result = await SubjectSupport.Participant(participants)
            .RestrictAsync(SubjectRef.ForParty(party), scope?.Reason ?? "DSAR_RESTRICTION", scope?.LegalBasis ?? string.Empty, end, cancellationToken).ConfigureAwait(false);
        return new SubjectRestrictResponse { Module = result.Module, Outcomes = SubjectSupport.Outcomes(result) };
    }
}

internal sealed class EraseSubjectHandler(IEnumerable<IDsarParticipant> participants, RequestContext context) : ICommandHandler<EraseSubject, SubjectEraseResponse>
{
    public async Task<Result<SubjectEraseResponse>> HandleAsync(EraseSubject command, CancellationToken cancellationToken)
    {
        if (!SubjectSupport.TryParty(command.Request.PartyId, out var party))
        {
            return SubjectSupport.Invalid("partyId is required.");
        }

        // Every DOC class is statutory: the participant restricts instead of deleting (a tombstone), and holds are honoured by the host's decorator.
        var result = await SubjectSupport.Participant(participants)
            .EraseAsync(SubjectRef.ForParty(party), SubjectSupport.Context(command.Request.Scope, context), cancellationToken).ConfigureAwait(false);
        return new SubjectEraseResponse { Module = result.Module, Outcomes = SubjectSupport.Outcomes(result) };
    }
}
