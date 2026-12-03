using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Finance.Commands;

/// <summary><c>fin.Dsar.export</c> (BO-FIN-16): the FIN data package of a party (read only).</summary>
internal sealed record ExportDsar(DsarExportRequest Request) : ICommand<DsarExportResponse>;

/// <summary><c>fin.Dsar.restrict</c> (BO-FIN-16): restricts the party's ledger records. The ledger is statutory: nothing is deleted.</summary>
internal sealed record RestrictDsar(DsarRestrictRequest Request) : ICommand<DsarRestrictResponse>;

/// <summary>Shared mapping of the FIN subject-rights routes onto the FIN participant.</summary>
internal static class DsarSupport
{
    /// <summary>The FIN participant by module key: the host wraps it (hold-aware decorator), so never match on the concrete type.</summary>
    public static IDsarParticipant Participant(IEnumerable<IDsarParticipant> participants) =>
        participants.Single(p => string.Equals(p.Module, "FIN", StringComparison.Ordinal));

    public static bool TryParty(PartyId? partyId, out PartyId party)
    {
        party = partyId ?? default;
        return partyId is { } p && p.Value != Guid.Empty;
    }

    public static DomainError Invalid() => DomainError.Of(ModuleCode.FIN, "VALIDATION", "partyId is required.");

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
        if (!DsarSupport.TryParty(command.Request.PartyId, out var party))
        {
            return DsarSupport.Invalid();
        }

        var result = await DsarSupport.Participant(participants)
            .ExportAsync(SubjectRef.ForParty(party), new DsarContext(Guid.NewGuid(), context.Actor.ToString(), null), cancellationToken).ConfigureAwait(false);
        return new DsarExportResponse { Module = result.Module, Outcomes = DsarSupport.Outcomes(result), ExportPayload = result.ExportPayload };
    }
}

internal sealed class RestrictDsarHandler(IEnumerable<IDsarParticipant> participants) : ICommandHandler<RestrictDsar, DsarRestrictResponse>
{
    public async Task<Result<DsarRestrictResponse>> HandleAsync(RestrictDsar command, CancellationToken cancellationToken)
    {
        if (!DsarSupport.TryParty(command.Request.PartyId, out var party))
        {
            return DsarSupport.Invalid();
        }

        // The participant keeps the legal basis it is given; an empty basis becomes the ledger retention basis (Art. 17(3)(b)).
        var scope = command.Request.Scope;
        var result = await DsarSupport.Participant(participants)
            .RestrictAsync(SubjectRef.ForParty(party), scope?.Reason ?? "DSAR_RESTRICTION", scope?.LegalBasis ?? string.Empty, scope?.RetentionEnd?.Value, cancellationToken).ConfigureAwait(false);
        return new DsarRestrictResponse { Module = result.Module, Outcomes = DsarSupport.Outcomes(result) };
    }
}
