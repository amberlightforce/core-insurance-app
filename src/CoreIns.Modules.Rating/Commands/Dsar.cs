using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Rating.Commands;

/// <summary><c>rat.Dsar.export</c> (BO-RAT-13): the RAT data package of a party (the worksheets behind their quotes and policies; read only).</summary>
internal sealed record ExportDsar(DsarExportRequest Request) : ICommand<DsarExportResponse>;

/// <summary>Routes the RAT export onto the RAT participant (the host wraps it, so it is found by module key, never by type).</summary>
internal sealed class ExportDsarHandler(IEnumerable<IDsarParticipant> participants, RequestContext context) : ICommandHandler<ExportDsar, DsarExportResponse>
{
    public async Task<Result<DsarExportResponse>> HandleAsync(ExportDsar command, CancellationToken cancellationToken)
    {
        if (command.Request.PartyId.Value == Guid.Empty)
        {
            return DomainError.Of(ModuleCode.RAT, "VALIDATION", "partyId is required.");
        }

        var participant = participants.Single(p => string.Equals(p.Module, "RAT", StringComparison.Ordinal));
        var result = await participant.ExportAsync(
            SubjectRef.ForParty(command.Request.PartyId), new DsarContext(command.Request.DsarTaskId ?? Guid.NewGuid(), context.Actor.ToString(), null), cancellationToken).ConfigureAwait(false);
        return new DsarExportResponse
        {
            Module = result.Module,
            Outcomes = result.Outcomes.Select(o => new DsarOutcome
            {
                RecordClass = o.RecordClass,
                Kind = Enum.Parse<DsarOutcome.KindValue>(o.Kind.ToString(), true),
                RecordCount = o.RecordCount,
                LegalBasis = o.LegalBasis,
                RetentionEnd = o.RetentionEnd,
                Detail = o.Detail,
            }).ToList(),
            ExportPayload = result.ExportPayload,
        };
    }
}
