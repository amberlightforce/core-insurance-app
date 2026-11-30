using System.Text.Json;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Channels.Events;

/// <summary>
/// Webhook fan-out (BO-CHN-08), an outbox consumer: queues one delivery per matching ACTIVE subscription of an APPROVED client of an ACTIVE partner.
/// A partner only receives events of policies in its own book (producer of record in the partner's codes); an event whose policy cannot be placed is
/// not delivered (fail closed). The unique (subscription, event) index makes a redelivered outbox event a no-op. Sending is done by the worker
/// (<c>WebhookDispatcher</c>) with HMAC signature and retry.
/// </summary>
internal sealed class WebhookEnqueuer(ChannelsDbContext db, ILegalEntityDirectory legalEntities, IClock clock, IServiceProvider services)
{
    public async Task EnqueueAsync(EventEnvelope envelope, string eventType, object payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!envelope.BusinessKeys.TryGetValue("policyId", out var policyKey) || services.GetService<IPartyProducerOfRecordService>() is not { } producers)
        {
            return;
        }

        var entity = legalEntities.Resolve(envelope.LegalEntity);
        var candidates = await (
            from s in db.WebhookSubscriptions.AsNoTracking()
            join c in db.Clients.AsNoTracking() on s.ClientId equals c.ClientId
            join p in db.Partners.AsNoTracking() on c.PartnerId equals p.PartnerId
            where s.LegalEntityId == entity && s.State == WebhookSubscriptionStates.Active && c.State == ClientStates.Approved && p.State == PartnerStates.Active
                && s.EventTypes.Contains(eventType)
            select new { s.SubscriptionId, p.ProducerCodes }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return;
        }

        string? producer;
        try
        {
            producer = (await producers.GetAsync(policyKey, null, cancellationToken).ConfigureAwait(false)).Current?.ProducerCode;
        }
        catch (DomainException)
        {
            return;
        }

        if (producer is null)
        {
            return;
        }

        var body = JsonSerializer.Serialize(new
        {
            eventId = envelope.EventId.Value, type = eventType, occurredAt = envelope.OccurredAt, policyId = policyKey, data = payload,
        });
        var now = clock.Now;
        foreach (var candidate in candidates.Where(c => c.ProducerCodes.Contains(producer, StringComparer.Ordinal)))
        {
            db.WebhookDeliveries.Add(new WebhookDeliveryRow
            {
                DeliveryId = Guid.CreateVersion7(), LegalEntityId = entity, SubscriptionId = candidate.SubscriptionId, EventId = envelope.EventId.Value, EventType = eventType,
                Payload = body, State = WebhookDeliveryStates.Pending, NextAttemptAt = now, CreatedAt = now,
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A redelivery of the same outbox event: the deliveries exist already.
            db.ChangeTracker.Clear();
        }
    }
}

/// <summary><c>pol.RenewalOffered</c> → webhook <c>pol.RenewalOffered</c> for partners that hold the policy.</summary>
internal sealed class RenewalOfferedWebhookHandler(WebhookEnqueuer enqueuer) : IEventHandler<RenewalOfferedV1>
{
    public const string Name = "CHN.RenewalOffered.Webhook";

    public const string WebhookType = "pol.RenewalOffered";

    public Task HandleAsync(EventEnvelope envelope, RenewalOfferedV1 payload, CancellationToken cancellationToken) =>
        enqueuer.EnqueueAsync(envelope, WebhookType, payload, cancellationToken);
}
