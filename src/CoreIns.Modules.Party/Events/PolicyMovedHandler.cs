using CoreIns.Modules.Party.Commands;
using CoreIns.Modules.Party.Contracts.Events;
using CoreIns.Modules.Party.Domain;
using CoreIns.Modules.Party.Persistence;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Party.Events;

/// <summary>
/// <c>pol.PolicyMoved</c> → the restructure request that asked for the move (BO-POL-15, REQ-PTY-124). A request is matched by source account,
/// target account and the policy being on its list; once POL has confirmed every listed policy the request is COMPLETED, and a merge withdraws
/// its source account (the policies were the only thing keeping it open). A redelivery adds nothing.
/// TODO(hardening): reopen or flag a request that stays REQUESTED for long; a merge is not reversible yet.
/// </summary>
internal sealed class PolicyMovedHandler(PartyDbContext db, ILegalEntityDirectory legalEntities, IClock clock, IEventPublisher events) : IEventHandler<PolicyMovedV1>
{
    public const string Name = "PTY.PolicyMoved.CompleteRestructure";

    public async Task HandleAsync(EventEnvelope envelope, PolicyMovedV1 payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(payload);
        if (!Guid.TryParse(envelope.AggregateId, out var policyGuid))
        {
            return;
        }

        var legalEntity = legalEntities.Resolve(envelope.LegalEntity);
        var requests = await db.AccountRestructures
            .Where(r => r.LegalEntityId == legalEntity && r.Status == RestructureSupport.Requested && r.SourceAccountId == payload.OldAccountId
                        && r.TargetAccountId == payload.NewAccountId && r.PolicyIds.Contains(policyGuid))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (requests.Count == 0)
        {
            return;
        }

        var now = clock.Now;
        foreach (var request in requests)
        {
            if (!request.MovedPolicyIds.Contains(policyGuid))
            {
                request.MovedPolicyIds = [.. request.MovedPolicyIds, policyGuid];
            }

            if (!request.PolicyIds.All(request.MovedPolicyIds.Contains))
            {
                continue;
            }

            request.Status = RestructureSupport.Done;
            if (request.Kind != "MERGE")
            {
                continue;
            }

            var source = await AccountSupport.LoadAsync(db, legalEntity, request.SourceAccountId, cancellationToken).ConfigureAwait(false);
            var target = await AccountSupport.LoadAsync(db, legalEntity, request.TargetAccountId, cancellationToken).ConfigureAwait(false);
            if (source is null || target is null || source.Status == AccountCatalogue.Withdrawn)
            {
                continue;
            }

            var today = RoleSupport.Today(clock);
            await AccountSupport.EndHolderRoleAsync(db, events, source, source.HolderPartyId, today, now, "system:PolicyMoved", cancellationToken).ConfigureAwait(false);
            var old = source.Status;
            source.Status = AccountCatalogue.Withdrawn;
            source.WithdrawnOn = today;
            source.WithdrawReason = $"Merged into {target.AccountNumber}";
            source.RecordVersion++;
            source.UpdatedAt = now;
            AccountSupport.PublishStatus(events, source, old);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
