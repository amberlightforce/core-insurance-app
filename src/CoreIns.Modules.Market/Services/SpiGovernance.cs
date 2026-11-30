using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Domain;
using CoreIns.Modules.Market.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Market.Services;

/// <summary>
/// Fail-closed gate of an SPI (BO-MKT-09): while an approved suspension of the SPI is live for the caller's legal entity, the call raises an
/// <c>UNAVAILABLE</c> <see cref="SpiException"/> (<c>SPI_SUSPENDED</c>) and no default is substituted. A suspension ends at its expiry.
/// </summary>
internal sealed class SpiSuspensionGuard(MarketDbContext db, IClock clock)
{
    public const string SuspendedCode = "SPI_SUSPENDED";

    public async ValueTask EnsureAvailableAsync(SpiKind kind, RequestContext? context, CancellationToken cancellationToken)
    {
        // TODO(hardening): a call without a legal-entity context (a background job) is not gated; give jobs an entity or gate stamp-wide.
        var entity = context?.LegalEntity?.Value;
        if (entity is null)
        {
            return;
        }

        var spi = SpiKinds.Code(kind);
        var now = clock.Now;
        var suspended = await db.SpiChanges.AsNoTracking().AnyAsync(
            c => c.Spi == spi && c.Kind == "SUSPEND" && c.Status == "APPLIED" && c.Expiry > now
                && db.LegalEntities.Any(e => e.LegalEntityId == c.LegalEntityId && e.Code == entity),
            cancellationToken).ConfigureAwait(false);
        if (suspended)
        {
            throw new SpiException(
                new SpiError(SpiErrorCategory.Unavailable, SuspendedCode),
                $"The {spi} SPI is suspended for this legal entity; the operation fails closed.");
        }
    }
}

/// <summary><c>mkt.Spi.catalogue</c> (REQ-MKT-081): the SPI kinds with the bound implementation, its version, the status and the pending changes.</summary>
internal sealed class MarketSpiService(MarketDbContext db, RequestContext context, IClock clock, IServiceProvider services) : IMarketSpiService
{
    public async Task<SpiCatalogueResponse> CatalogueAsync(SpiStatus? status = null, CancellationToken cancellationToken = default)
    {
        var code = context.LegalEntity?.Value ?? throw new InvalidOperationException("No authenticated legal entity.");
        var entityId = await db.LegalEntities.AsNoTracking().Where(e => e.Code == code).Select(e => e.LegalEntityId).SingleAsync(cancellationToken).ConfigureAwait(false);
        var changes = await db.SpiChanges.AsNoTracking().Where(c => c.LegalEntityId == entityId).OrderBy(c => c.RequestedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.Now;

        var items = new List<SpiCatalogueItem>();
        foreach (var info in SpiKinds.All)
        {
            var spi = SpiKinds.Code(info.Kind);
            var implementations = SpiKinds.Implementations(services, info.Kind);
            var own = changes.Where(c => c.Spi == spi).ToList();

            // The latest applied bind wins while its implementation is still in the pack set; otherwise the host registration (the last one) stands.
            var applied = own.Where(c => c.Kind == "BIND" && c.Status == "APPLIED").OrderBy(c => c.DecidedAt).LastOrDefault();
            var bound = applied is not null ? implementations.FirstOrDefault(i => i.Handle == applied.Implementation) : null;
            bound ??= implementations.Count > 0 ? implementations[^1] : null;

            var live = own.Where(c => c.Kind == "SUSPEND" && c.Status == "APPLIED" && c.Expiry > now).OrderBy(c => c.Expiry).LastOrDefault();
            var itemStatus = live is not null ? SpiStatus.Suspended : bound is null ? SpiStatus.Unbound : SpiStatus.Bound;
            if (status is { } wanted && wanted != itemStatus)
            {
                continue;
            }

            items.Add(new SpiCatalogueItem
            {
                Spi = info.Kind,
                Axis = info.Axis,
                Implementation = bound?.Handle,
                PackVersion = bound?.Version,
                Alternatives = implementations.Select(i => i.Handle).ToList(),
                Status = itemStatus,
                Suspension = live is null ? null : View(live),
                Pending = own.Where(c => c.Status == "PENDING_APPROVAL").Select(View).ToList(),
            });
        }

        return new SpiCatalogueResponse { Spis = items };
    }

    private static SpiChangeView View(SpiChangeRow row) => new()
    {
        BindingId = row.Id,
        Kind = row.Kind == "BIND" ? SpiChangeView.KindValue.Bind : SpiChangeView.KindValue.Suspend,
        Status = row.Status == "APPLIED" ? SpiChangeStatus.Applied : SpiChangeStatus.PendingApproval,
        Implementation = row.Implementation,
        Reason = row.Reason,
        Expiry = row.Expiry,
    };
}
