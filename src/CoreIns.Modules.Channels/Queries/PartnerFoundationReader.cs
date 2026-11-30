using System.Globalization;
using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Channels.Queries;

/// <summary>Reads of the partner API foundation (BO-CHN-08): API products and webhook deliveries.</summary>
internal sealed class PartnerFoundationReader(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, PartnerAdminAccess access)
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;

    private LegalEntityId Entity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    /// <summary>One API product; null when unknown.</summary>
    public async Task<ApiProductGetResponse?> GetProductAsync(Guid productId, CancellationToken cancellationToken)
    {
        var entity = Entity;
        var row = await db.ApiProducts.AsNoTracking().SingleOrDefaultAsync(p => p.LegalEntityId == entity && p.ProductId == productId, cancellationToken).ConfigureAwait(false);
        return row is null ? null : new ApiProductGetResponse { Product = PartnerSupport.ToView(row) };
    }

    /// <summary>API products, newest first; optionally one state.</summary>
    public async Task<ApiProductListPage> ListProductsAsync(string? state, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var entity = Entity;
        var query = db.ApiProducts.AsNoTracking().Where(p => p.LegalEntityId == entity);
        if (!string.IsNullOrWhiteSpace(state))
        {
            var wanted = state.Trim().ToUpperInvariant();
            query = query.Where(p => p.State == wanted);
        }

        var (offset, size) = Paging(cursor, limit);
        var rows = await query.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Code).Skip(offset).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ApiProductListPage
        {
            Items = [.. rows.Take(size).Select(r => new ApiProductListItem { Product = PartnerSupport.ToView(r) })],
            NextCursor = rows.Count > size ? (offset + size).ToString(CultureInfo.InvariantCulture) : null,
            Limit = size,
        };
    }

    /// <summary>Webhook deliveries, newest first. Staff see all; a partner sees those of its own subscriptions only (null when it has no approved client).</summary>
    public async Task<WebhookDeliveriesPage?> ListDeliveriesAsync(Guid? subscriptionId, string? state, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var entity = Entity;
        var subscriptions = db.WebhookSubscriptions.AsNoTracking().Where(s => s.LegalEntityId == entity);
        if (!access.IsStaff)
        {
            var caller = await access.CallerAsync(cancellationToken).ConfigureAwait(false);
            if (caller is null)
            {
                return null;
            }

            var own = caller.ClientId;
            subscriptions = subscriptions.Where(s => s.ClientId == own);
        }

        if (subscriptionId is { } one)
        {
            subscriptions = subscriptions.Where(s => s.SubscriptionId == one);
        }

        var query = db.WebhookDeliveries.AsNoTracking().Where(d => d.LegalEntityId == entity && subscriptions.Any(s => s.SubscriptionId == d.SubscriptionId));
        if (!string.IsNullOrWhiteSpace(state))
        {
            var wanted = state.Trim().ToUpperInvariant();
            query = query.Where(d => d.State == wanted);
        }

        var (offset, size) = Paging(cursor, limit);
        var rows = await query.OrderByDescending(d => d.CreatedAt).ThenBy(d => d.DeliveryId).Skip(offset).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new WebhookDeliveriesPage
        {
            Items = [.. rows.Take(size).Select(r => new WebhookDeliveriesItem { Delivery = PartnerSupport.ToView(r) })],
            NextCursor = rows.Count > size ? (offset + size).ToString(CultureInfo.InvariantCulture) : null,
            Limit = size,
        };
    }

    private static (int Offset, int Size) Paging(string? cursor, int? limit) =>
        (int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0, Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit));
}
