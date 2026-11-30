using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Domain;
using CoreIns.Modules.Market.Persistence;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Market.Commands;

internal sealed record BindSpi(SpiBindRequest Request) : ICommand<SpiBindResponse>;

internal sealed record SuspendSpi(SpiSuspendRequest Request) : ICommand<SpiSuspendResponse>;

/// <summary>
/// Maker-checker bind and suspend of an SPI (BO-MKT-09, REQ-MKT-002, REQ-MKT-124). The maker's call writes a PENDING_APPROVAL change; a different
/// person confirms it with its id and only then does it take effect. A binding can only name an implementation the deployed pack set provides and is
/// refused in Production (the host binding stays authoritative); a suspension is allowed everywhere and ends at its expiry.
/// </summary>
internal sealed class SpiChangeEngine(MarketDbContext db, RequestContext context, IClock clock, IHostEnvironment environment, IServiceProvider services)
{
    private const string Pending = "PENDING_APPROVAL";
    private const string Applied = "APPLIED";
    private const string Bind = "BIND";
    private const string Suspend = "SUSPEND";
    private static readonly TimeSpan MaxSuspension = TimeSpan.FromDays(30);

    private static DomainException Refuse(string code, string detail) => new(DomainError.Of(ModuleCode.MKT, code, detail));

    private static string Actor(ActorRef actor) => ActivationSupport.Actor(actor);

    private async Task<LegalEntityRow> EntityAsync(CancellationToken ct)
    {
        if (context.Actor.Kind != ActorKind.User)
        {
            throw Refuse("SOD-VIOLATION", "A person must take SPI binding changes.");
        }

        var code = context.LegalEntity?.Value ?? throw new InvalidOperationException("No authenticated legal entity.");
        return await db.LegalEntities.AsNoTracking().SingleAsync(e => e.Code == code, ct).ConfigureAwait(false);
    }

    private static string ReasonOf(string? reason)
    {
        var text = reason?.Trim() ?? string.Empty;
        return text.Length is < 20 or > 128
            ? throw Refuse("SPI-VALIDATION", "A reason of 20 to 128 characters is required.")
            : text;
    }

    private static SpiKind KindOf(SpiKind? spi) =>
        spi ?? throw Refuse("SPI-VALIDATION", "The SPI kind is required.");

    private SpiChangeRow NewRow(LegalEntityRow entity, SpiKind kind, string type, string reason) => new()
    {
        Id = Guid.CreateVersion7(), LegalEntityId = entity.LegalEntityId, Spi = SpiKinds.Code(kind), Kind = type, Status = Pending, Reason = reason,
        RequestedBy = Actor(context.Actor), RequestedPrincipal = context.OnBehalfOf is { } principal ? Actor(principal) : null, RequestedAt = clock.Now,
    };

    /// <summary>The checker is never the maker, nor the maker's principal (and the reverse), PITFALLS 5.</summary>
    private void EnsureOtherPerson(SpiChangeRow row)
    {
        var mine = new HashSet<string> { Actor(context.Actor) };
        if (context.OnBehalfOf is { } principal)
        {
            mine.Add(Actor(principal));
        }

        if (mine.Contains(row.RequestedBy) || (row.RequestedPrincipal is not null && mine.Contains(row.RequestedPrincipal)))
        {
            throw Refuse("SOD-VIOLATION", "The person who requested the change cannot confirm it.");
        }
    }

    private async Task<SpiChangeRow> PendingAsync(LegalEntityRow entity, Guid id, string type, CancellationToken ct)
    {
        var row = await db.SpiChanges.SingleOrDefaultAsync(c => c.Id == id && c.LegalEntityId == entity.LegalEntityId && c.Kind == type, ct).ConfigureAwait(false)
            ?? throw Refuse("SPI-CHANGE-NOT-FOUND", "No such change exists for this legal entity.");
        if (row.Status != Pending)
        {
            throw Refuse("STALE", "The change is no longer pending.");
        }

        EnsureOtherPerson(row);
        return row;
    }

    private async Task<bool> HasPendingAsync(LegalEntityRow entity, SpiKind kind, string type, CancellationToken ct)
    {
        var spi = SpiKinds.Code(kind);
        return await db.SpiChanges.AnyAsync(c => c.LegalEntityId == entity.LegalEntityId && c.Spi == spi && c.Kind == type && c.Status == Pending, ct).ConfigureAwait(false);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Refuse("STALE", "The change was decided by someone else.");
        }
        catch (DbUpdateException)
        {
            // The unique index of one pending change per entity, SPI and kind lost a race.
            throw Refuse("STALE", "Another change of this SPI is already waiting for approval.");
        }
    }

    private (SpiImplementation Implementation, SpiKind Kind) CheckBinding(SpiKind kind, string? implementation)
    {
        if (environment.IsProduction())
        {
            throw Refuse("SPI-PRODUCTION-BOUND", "Binding changes are not allowed in Production; the host configuration binding is authoritative.");
        }

        if (string.IsNullOrWhiteSpace(implementation) || implementation.Length > 200)
        {
            throw Refuse("SPI-VALIDATION", "An implementation handle is required.");
        }

        var found = SpiKinds.Implementations(services, kind).FirstOrDefault(i => i.Handle == implementation)
            ?? throw Refuse("SPI-NOT-IN-PACK-SET", $"'{implementation}' is not provided by the deployed pack set for {SpiKinds.Code(kind)}.");
        return (found, kind);
    }

    public async Task<SpiBindResponse> BindAsync(SpiBindRequest r, CancellationToken ct)
    {
        var entity = await EntityAsync(ct).ConfigureAwait(false);
        if (r.BindingId is { } id)
        {
            var row = await PendingAsync(entity, id, Bind, ct).ConfigureAwait(false);
            var kind = SpiKinds.Parse(row.Spi) ?? throw Refuse("SPI-UNKNOWN", "The SPI kind is unknown.");
            var (impl, _) = CheckBinding(kind, row.Implementation);
            if (!context.DryRun)
            {
                row.Status = Applied;
                row.DecidedBy = Actor(context.Actor);
                row.DecidedPrincipal = context.OnBehalfOf is { } principal ? Actor(principal) : null;
                row.DecidedAt = clock.Now;
                row.RecordVersion++;
                await SaveAsync(ct).ConfigureAwait(false);
            }

            return new SpiBindResponse { BindingId = row.Id, Spi = kind, ImplementationHandle = impl.Handle, PackVersion = impl.Version, Status = context.DryRun ? SpiChangeStatus.PendingApproval : SpiChangeStatus.Applied };
        }

        var requested = KindOf(r.Spi);
        var reason = ReasonOf(r.Reason);
        var (found, _) = CheckBinding(requested, r.Implementation);
        if (await HasPendingAsync(entity, requested, Bind, ct).ConfigureAwait(false))
        {
            throw Refuse("STALE", "A binding change of this SPI is already waiting for approval.");
        }

        var created = NewRow(entity, requested, Bind, reason);
        created.Implementation = found.Handle;
        db.SpiChanges.Add(created);
        await SaveAsync(ct).ConfigureAwait(false);
        return new SpiBindResponse { BindingId = created.Id, Spi = requested, ImplementationHandle = found.Handle, PackVersion = found.Version, Status = SpiChangeStatus.PendingApproval };
    }

    public async Task<SpiSuspendResponse> SuspendAsync(SpiSuspendRequest r, CancellationToken ct)
    {
        var entity = await EntityAsync(ct).ConfigureAwait(false);
        var now = clock.Now;
        if (r.BindingId is { } id)
        {
            var row = await PendingAsync(entity, id, Suspend, ct).ConfigureAwait(false);
            var kind = SpiKinds.Parse(row.Spi) ?? throw Refuse("SPI-UNKNOWN", "The SPI kind is unknown.");
            if (row.Expiry is not { } expiry || expiry <= now)
            {
                throw Refuse("SPI-VALIDATION", "The suspension has already expired; request it again.");
            }

            if (!context.DryRun)
            {
                row.Status = Applied;
                row.DecidedBy = Actor(context.Actor);
                row.DecidedPrincipal = context.OnBehalfOf is { } principal ? Actor(principal) : null;
                row.DecidedAt = now;
                row.RecordVersion++;
                await SaveAsync(ct).ConfigureAwait(false);
            }

            return new SpiSuspendResponse { BindingId = row.Id, Spi = kind, Status = context.DryRun ? SpiChangeStatus.PendingApproval : SpiChangeStatus.Applied, Expiry = expiry };
        }

        var requested = KindOf(r.Spi);
        var reason = ReasonOf(r.Reason);
        if (r.Expiry is not { } end || end <= now || end > now + MaxSuspension)
        {
            throw Refuse("SPI-VALIDATION", "The expiry must be in the future and at most 30 days ahead.");
        }

        if (await HasPendingAsync(entity, requested, Suspend, ct).ConfigureAwait(false))
        {
            throw Refuse("STALE", "A suspension of this SPI is already waiting for approval.");
        }

        var created = NewRow(entity, requested, Suspend, reason);
        created.Expiry = end;
        if (!context.DryRun)
        {
            db.SpiChanges.Add(created);
            await SaveAsync(ct).ConfigureAwait(false);
        }

        return new SpiSuspendResponse { BindingId = created.Id, Spi = requested, Status = SpiChangeStatus.PendingApproval, Expiry = end };
    }
}

internal sealed class BindSpiHandler(SpiChangeEngine engine) : ICommandHandler<BindSpi, SpiBindResponse>
{
    public async Task<Result<SpiBindResponse>> HandleAsync(BindSpi c, CancellationToken ct)
    {
        try { return await engine.BindAsync(c.Request, ct).ConfigureAwait(false); }
        catch (DomainException ex) { return ex.Error; }
    }
}

internal sealed class SuspendSpiHandler(SpiChangeEngine engine) : ICommandHandler<SuspendSpi, SpiSuspendResponse>
{
    public async Task<Result<SpiSuspendResponse>> HandleAsync(SuspendSpi c, CancellationToken ct)
    {
        try { return await engine.SuspendAsync(c.Request, ct).ConfigureAwait(false); }
        catch (DomainException ex) { return ex.Error; }
    }
}

internal sealed class BindSpiAuditor : ICommandAuditor<BindSpi, SpiBindResponse>
{
    public CommandAuditFacts Describe(BindSpi c, Result<SpiBindResponse>? result) => new()
    {
        ObjectRef = result is { IsSuccess: true } ok ? new ObjectRef(ModuleCode.MKT, "SpiBinding", ok.Value.BindingId.ToString("D")) : new ObjectRef(ModuleCode.MKT, "Spi", c.Request.Spi?.ToString() ?? "unknown"),
        BusinessKeys = BusinessKeys.Empty.With("spi", c.Request.Spi?.ToString() ?? "unknown"),
        Changes = result is { IsSuccess: true } ok2 ? AuditDiff.Compute(new { status = "NONE" }, new { status = ok2.Value.Status.ToString(), implementation = ok2.Value.ImplementationHandle }) : [],
    };
}

internal sealed class SuspendSpiAuditor : ICommandAuditor<SuspendSpi, SpiSuspendResponse>
{
    public CommandAuditFacts Describe(SuspendSpi c, Result<SpiSuspendResponse>? result) => new()
    {
        ObjectRef = result is { IsSuccess: true } ok ? new ObjectRef(ModuleCode.MKT, "SpiBinding", ok.Value.BindingId.ToString("D")) : new ObjectRef(ModuleCode.MKT, "Spi", c.Request.Spi?.ToString() ?? "unknown"),
        BusinessKeys = BusinessKeys.Empty.With("spi", c.Request.Spi?.ToString() ?? "unknown"),
        Changes = result is { IsSuccess: true } ok2 ? AuditDiff.Compute(new { status = "NONE" }, new { status = ok2.Value.Status.ToString() }) : [],
    };
}
