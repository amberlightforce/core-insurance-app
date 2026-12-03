using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Policy.Commands.Dsar;

/// <summary><c>pol.Dsar.export</c> (BO-POL-12): the POL data package of a party (read only).</summary>
internal sealed record ExportDsar(DsarExportRequest Request) : ICommand<DsarExportResponse>;

/// <summary><c>pol.Dsar.restrict</c> (BO-POL-12): restricts the party's policy records. They are statutory: nothing is deleted (no DELETE grant).</summary>
internal sealed record RestrictDsar(DsarRestrictRequest Request) : ICommand<DsarRestrictResponse>;

/// <summary>Shared mapping of the POL subject-rights routes onto the POL participant.</summary>
internal static class DsarSupport
{
    /// <summary>The POL participant by module key: the host wraps it (hold-aware decorator), so never match on the concrete type.</summary>
    public static IDsarParticipant Participant(IEnumerable<IDsarParticipant> participants) =>
        participants.Single(p => string.Equals(p.Module, "POL", StringComparison.Ordinal));

    public static DomainError Invalid() => DomainError.Of(ModuleCode.POL, "VALIDATION", "partyId is required.");

    public static IReadOnlyList<DsarOutcome> Outcomes(DsarModuleResult result) =>
        result.Outcomes.Select(o => new DsarOutcome
        {
            RecordClass = o.RecordClass,
            Kind = Enum.Parse<DsarOutcome.KindValue>(o.Kind.ToString(), true),
            RecordCount = o.RecordCount,
            LegalBasis = o.LegalBasis,
            RetentionEnd = o.RetentionEnd,
            Detail = o.Detail,
        }).ToList();
}

internal sealed class ExportDsarHandler(IEnumerable<IDsarParticipant> participants, RequestContext context) : ICommandHandler<ExportDsar, DsarExportResponse>
{
    public async Task<Result<DsarExportResponse>> HandleAsync(ExportDsar command, CancellationToken cancellationToken)
    {
        if (command.Request.PartyId.Value == Guid.Empty)
        {
            return DsarSupport.Invalid();
        }

        var result = await DsarSupport.Participant(participants)
            .ExportAsync(SubjectRef.ForParty(command.Request.PartyId), new DsarContext(command.Request.DsarTaskId ?? Guid.NewGuid(), context.Actor.ToString(), null), cancellationToken).ConfigureAwait(false);
        return new DsarExportResponse { Module = result.Module, Outcomes = DsarSupport.Outcomes(result), ExportPayload = result.ExportPayload };
    }
}

internal sealed class RestrictDsarHandler(IEnumerable<IDsarParticipant> participants) : ICommandHandler<RestrictDsar, DsarRestrictResponse>
{
    public async Task<Result<DsarRestrictResponse>> HandleAsync(RestrictDsar command, CancellationToken cancellationToken)
    {
        if (command.Request.PartyId.Value == Guid.Empty)
        {
            return DsarSupport.Invalid();
        }

        // The participant keeps the legal basis it is given; an empty basis stays empty (the record class carries the retention basis).
        // TODO(hardening): "lift" of a restriction (the PRD input) is not built: the app role has no DELETE on pol.dsar_restriction.
        var scope = command.Request.Scope;
        var result = await DsarSupport.Participant(participants)
            .RestrictAsync(SubjectRef.ForParty(command.Request.PartyId), scope?.Reason ?? "DSAR_RESTRICTION", scope?.LegalBasis ?? string.Empty, scope?.RetentionEnd?.Value, cancellationToken).ConfigureAwait(false);
        return new DsarRestrictResponse { Module = result.Module, Outcomes = DsarSupport.Outcomes(result) };
    }
}
