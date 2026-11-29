using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Finance.Commands;

/// <summary><c>fin.Ifrs17Group.correctAssignment</c>: documented correction of a term's IFRS 17 group (reversal plus new assignment version).</summary>
internal sealed record CorrectIfrs17Assignment(Ifrs17GroupCorrectAssignmentRequest Request) : ICommand<Ifrs17GroupCorrectAssignmentResponse>;

internal sealed class CorrectIfrs17AssignmentHandler(Ifrs17Assigner assigner, RequestContext context, ILegalEntityDirectory legalEntities)
    : ICommandHandler<CorrectIfrs17Assignment, Ifrs17GroupCorrectAssignmentResponse>
{
    public Task<Result<Ifrs17GroupCorrectAssignmentResponse>> HandleAsync(CorrectIfrs17Assignment command, CancellationToken cancellationToken)
    {
        if (ManualJournalScope.Of(context, legalEntities) is not { } entity)
        {
            return Task.FromResult<Result<Ifrs17GroupCorrectAssignmentResponse>>(DomainError.Of(ModuleCode.FIN, "VALIDATION", "The legal entity is not served by this stamp."));
        }

        return assigner.CorrectAsync(entity.Id.Value, command.Request, context.DryRun, cancellationToken);
    }
}
