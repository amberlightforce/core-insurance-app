using CoreIns.Modules.Finance.Services;
using CoreIns.Modules.Reinsurance.Contracts.Events;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;

namespace CoreIns.Modules.Finance.Posting;

/// <summary>
/// RI RIContractActivated (REQ-FIN-139, BO-FIN-14a): creates the reinsurance-held IFRS 17 group of the contract and its assignment, once. A contract with an
/// open-ended or unusable period is not assigned (the group would have no coverage span); the read answers pending for it.
/// </summary>
internal sealed class RiContractActivatedHandler(Ifrs17Assigner assigner, ILegalEntityDirectory legalEntities) : IEventHandler<RIContractActivatedV1>
{
    public async Task HandleAsync(EventEnvelope envelope, RIContractActivatedV1 payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Period.End is not { } end)
        {
            return;
        }

        var legalEntity = legalEntities.Resolve(envelope.LegalEntity).Value;
        await assigner.AssignRiContractAsync(
            legalEntity, envelope.LegalEntity.Value, payload.RiContractId.Value, payload.ContractNumber, payload.ContractType, payload.Period.Start.Value, end.Value, payload.Currency.Code,
            cancellationToken).ConfigureAwait(false);
    }
}
