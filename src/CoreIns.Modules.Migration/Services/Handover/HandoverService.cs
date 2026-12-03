using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CoreIns.Modules.Migration.Domain;
using CoreIns.Modules.Migration.Persistence;
using CoreIns.Modules.Migration.Services.Waves;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CoreIns.Modules.Migration.Services.Handover;

/// <summary>Lifecycle of a hand-over unit (BO-MIG-14).</summary>
internal static class HandoverState
{
    public const string Pending = "PENDING";
    public const string Handed = "HANDED";
    public const string Confirmed = "CONFIRMED";
}

internal static class HandoverKind
{
    /// <summary>One vehicle reported to the Information Centre (BR-MIG-022).</summary>
    public const string BureauVehicle = "BUREAU_VEHICLE";

    /// <summary>One legacy fiscal document whose credits the core issues (BR-MIG-021).</summary>
    public const string FiscalDocument = "FISCAL_DOCUMENT";
}

/// <summary>The legal basis of a unit. The bureau submission manner and the fiscal types are unsettled (OQ-012), so every unit is Unverified.</summary>
internal static class HandoverLegal
{
    public const string Unverified = "UNVERIFIED";

    // TODO(hardening): read the settled status from MKT once OQ-012 is answered; until then nothing is Settled and Production refuses.
    public static bool IsSettled(string status) => false;
}

/// <summary><c>mig.handover_unit</c>: one vehicle or fiscal document handed from legacy to the core on a cut date; records the evidence only, CMP transmits.</summary>
internal sealed class HandoverUnitRow
{
    public Guid UnitId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid WaveId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string UnitKey { get; set; } = string.Empty;

    public string PolicyKey { get; set; } = string.Empty;

    public DateOnly CutDate { get; set; }

    public string State { get; set; } = HandoverState.Pending;

    public string LegalStatus { get; set; } = HandoverLegal.Unverified;

    public string? HandoverId { get; set; }

    public string? HandoverNote { get; set; }

    public string? EvidenceRef { get; set; }

    public Instant RegisteredAt { get; set; }

    public string RegisteredBy { get; set; } = string.Empty;

    public Instant? HandedAt { get; set; }

    public Instant? ConfirmedAt { get; set; }

    public string? ConfirmedBy { get; set; }

    public int RecordVersion { get; set; }
}

internal static class HandoverModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<HandoverUnitRow>(e =>
        {
            e.ToTable("handover_unit", t =>
            {
                t.HasCheckConstraint("ck_handover_unit_state", "state IN ('PENDING','HANDED','CONFIRMED')");
                t.HasCheckConstraint("ck_handover_unit_kind", "kind IN ('BUREAU_VEHICLE','FISCAL_DOCUMENT')");
                t.HasCheckConstraint("ck_handover_unit_legal", "legal_status IN ('UNVERIFIED','PENDING_OPINION','SETTLED')");
            });
            e.HasKey(r => r.UnitId).HasName("pk_handover_unit");
            e.Property(r => r.UnitId).HasColumnName("unit_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.WaveId).HasColumnName("wave_id");
            e.Property(r => r.Kind).HasColumnName("kind");
            e.Property(r => r.UnitKey).HasColumnName("unit_key");
            e.Property(r => r.PolicyKey).HasColumnName("policy_key");
            e.Property(r => r.CutDate).HasColumnName("cut_date");
            e.Property(r => r.State).HasColumnName("state");
            e.Property(r => r.LegalStatus).HasColumnName("legal_status");
            e.Property(r => r.HandoverId).HasColumnName("handover_id");
            e.Property(r => r.HandoverNote).HasColumnName("handover_note");
            e.Property(r => r.EvidenceRef).HasColumnName("evidence_ref");
            e.Property(r => r.RegisteredAt).HasColumnName("registered_at").HasColumnType("timestamptz");
            e.Property(r => r.RegisteredBy).HasColumnName("registered_by");
            e.Property(r => r.HandedAt).HasColumnName("handed_at").HasColumnType("timestamptz");
            e.Property(r => r.ConfirmedAt).HasColumnName("confirmed_at").HasColumnType("timestamptz");
            e.Property(r => r.ConfirmedBy).HasColumnName("confirmed_by");
            e.Property(r => r.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            e.HasIndex(r => new { r.LegalEntityId, r.WaveId, r.Kind, r.UnitKey }).IsUnique().HasDatabaseName("ux_handover_unit_key");
            e.HasIndex(r => new { r.LegalEntityId, r.WaveId, r.State }).HasDatabaseName("ix_handover_unit_wave_state");
        });
    }
}

internal sealed record HandoverRegisterBody(Guid? WaveId, string? Kind, string? UnitKey, string? PolicyKey, string? CutDate);

internal sealed record HandoverHandoffBody(Guid? WaveId, string? Kind, string? Note);

internal sealed record HandoverConfirmBody(Guid? Id, string? EvidenceRef);

internal sealed record HandoverUnitView(
    Guid Id, Guid WaveId, string Kind, string UnitKey, string PolicyKey, string CutDate, string State, string LegalStatus, string? HandoverId, string? EvidenceRef,
    DateTimeOffset RegisteredAt, DateTimeOffset? HandedAt, DateTimeOffset? ConfirmedAt);

internal sealed record HandoverUnitListView(int Total, IReadOnlyList<HandoverUnitView> Items);

internal sealed record HandoverFileView(string HandoverId, string FileName, string Format, int Count, string Content, IReadOnlyList<HandoverUnitView> Items);

/// <summary>
/// Bureau and fiscal hand-overs (BO-MIG-14, BR-MIG-021/022). Each vehicle for the Information Centre and each fiscal document is a unit of a wave that moves
/// PENDING, HANDED, CONFIRMED. This service records the unit, the cut date and the evidence; the transmission itself belongs to CMP and no external service
/// is called. A wave cannot close while one of its units is not CONFIRMED (<see cref="OpenUnitsAsync"/>). The legal values are Unverified (OQ-012):
/// hand-off and confirmation are refused in Production.
/// </summary>
internal sealed partial class HandoverService(MigrationDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IHostEnvironment environment)
{
    public const int MaxPage = 500;
    public const int MaxHandoff = 500;

    private static readonly string[] Kinds = [HandoverKind.BureauVehicle, HandoverKind.FiscalDocument];
    private static readonly string[] States = [HandoverState.Pending, HandoverState.Handed, HandoverState.Confirmed];

    private LegalEntityId LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static DomainError Invalid(string detail) => DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, detail);

    [GeneratedRegex("^[A-Za-z0-9._:/-]{1,64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex KeyPattern();

    /// <summary>The not-confirmed units of a wave, for the wave close check. Empty when every unit is CONFIRMED.</summary>
    public async Task<IReadOnlyList<string>> OpenUnitsAsync(Guid waveId, LegalEntityId legalEntity, CancellationToken cancellationToken)
    {
        var counts = await db.HandoverUnits.AsNoTracking().Where(u => u.LegalEntityId == legalEntity && u.WaveId == waveId && u.State != HandoverState.Confirmed)
            .GroupBy(u => new { u.Kind, u.State }).Select(g => new { g.Key.Kind, g.Key.State, Count = g.Count() }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. counts.OrderBy(c => c.Kind, StringComparer.Ordinal).ThenBy(c => c.State, StringComparer.Ordinal).Select(c => $"{c.Count} {c.Kind} unit(s) {c.State}")];
    }

    public async Task<Result<HandoverUnitView>> RegisterAsync(HandoverRegisterBody body, CancellationToken cancellationToken)
    {
        var kind = body.Kind?.Trim().ToUpperInvariant();
        var unitKey = body.UnitKey?.Trim() ?? string.Empty;
        var policyKey = body.PolicyKey?.Trim() ?? string.Empty;
        if (body.WaveId is not { } waveId || kind is null || !Kinds.Contains(kind) || !KeyPattern().IsMatch(unitKey) || !KeyPattern().IsMatch(policyKey)
            || !DateOnly.TryParseExact(body.CutDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var cutDate))
        {
            return Invalid("Give the wave, the kind (BUREAU_VEHICLE or FISCAL_DOCUMENT), an opaque unit reference and policy key of 1 to 64 characters (letters, digits, . _ : / -) and the cut date (yyyy-MM-dd).");
        }

        var legalEntity = LegalEntity;
        var wave = await db.Waves.AsNoTracking().FirstOrDefaultAsync(w => w.WaveId == waveId && w.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (wave is null)
        {
            return MigrationErrors.NotFound("The wave");
        }

        var existing = await db.HandoverUnits.AsNoTracking().FirstOrDefaultAsync(
            u => u.LegalEntityId == legalEntity && u.WaveId == waveId && u.Kind == kind && u.UnitKey == unitKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return ToView(existing);
        }

        if (wave.Status == WaveStatus.Closed)
        {
            return MigrationErrors.State($"Wave {wave.Name} is closed; it takes no new hand-over units.");
        }

        var row = new HandoverUnitRow
        {
            UnitId = Guid.CreateVersion7(), LegalEntityId = legalEntity, WaveId = waveId, Kind = kind, UnitKey = unitKey, PolicyKey = policyKey, CutDate = cutDate,
            State = HandoverState.Pending, LegalStatus = HandoverLegal.Unverified, RegisteredAt = clock.Now, RegisteredBy = context.Actor.ToString(), RecordVersion = 1,
        };
        db.HandoverUnits.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent registration of the same unit won: return it.
            db.ChangeTracker.Clear();
            var winner = await db.HandoverUnits.AsNoTracking().FirstAsync(
                u => u.LegalEntityId == legalEntity && u.WaveId == waveId && u.Kind == kind && u.UnitKey == unitKey, cancellationToken).ConfigureAwait(false);
            return ToView(winner);
        }

        return ToView(row);
    }

    public async Task<Result<HandoverUnitListView>> ListAsync(Guid? waveId, string? kind, string? state, int? limit, int? offset, CancellationToken cancellationToken)
    {
        var kindFilter = kind?.Trim().ToUpperInvariant();
        var stateFilter = state?.Trim().ToUpperInvariant();
        if ((kindFilter is not null && !Kinds.Contains(kindFilter)) || (stateFilter is not null && !States.Contains(stateFilter)))
        {
            return Invalid("kind is BUREAU_VEHICLE or FISCAL_DOCUMENT; state is PENDING, HANDED or CONFIRMED.");
        }

        if (limit is < 1 or > MaxPage || offset is < 0)
        {
            return Invalid($"limit is 1 to {MaxPage} and offset is not negative.");
        }

        var legalEntity = LegalEntity;
        var query = db.HandoverUnits.AsNoTracking().Where(u => u.LegalEntityId == legalEntity);
        if (waveId is not null)
        {
            query = query.Where(u => u.WaveId == waveId);
        }

        if (kindFilter is not null)
        {
            query = query.Where(u => u.Kind == kindFilter);
        }

        if (stateFilter is not null)
        {
            query = query.Where(u => u.State == stateFilter);
        }

        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var rows = await query.OrderBy(u => u.RegisteredAt).ThenBy(u => u.UnitId).Skip(offset ?? 0).Take(limit ?? 100).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new HandoverUnitListView(total, [.. rows.Select(ToView)]);
    }

    public async Task<Result<HandoverFileView>> HandoffAsync(HandoverHandoffBody body, CancellationToken cancellationToken)
    {
        var kind = body.Kind?.Trim().ToUpperInvariant();
        var note = body.Note?.Trim();
        if ((kind is not null && !Kinds.Contains(kind)) || note is { Length: > 500 })
        {
            return Invalid("kind is BUREAU_VEHICLE or FISCAL_DOCUMENT and note is at most 500 characters.");
        }

        var legalEntity = LegalEntity;
        var query = db.HandoverUnits.Where(u => u.LegalEntityId == legalEntity && u.State == HandoverState.Pending);
        if (body.WaveId is not null)
        {
            query = query.Where(u => u.WaveId == body.WaveId);
        }

        if (kind is not null)
        {
            query = query.Where(u => u.Kind == kind);
        }

        var pending = await query.OrderBy(u => u.RegisteredAt).ThenBy(u => u.UnitId).Take(MaxHandoff).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (pending.Count > 0 && Refused(pending.Select(u => u.LegalStatus)) is { } refusal)
        {
            return refusal;
        }

        var now = clock.Now;
        var handoverId = "HV-" + Guid.CreateVersion7().ToString("N")[..12].ToUpperInvariant();
        var csv = new StringBuilder("unit_id,kind,unit_key,policy_key,cut_date\r\n");
        foreach (var row in pending)
        {
            row.State = HandoverState.Handed;
            row.HandoverId = handoverId;
            row.HandoverNote = string.IsNullOrEmpty(note) ? null : note;
            row.HandedAt = now;
            row.RecordVersion++;
            csv.Append(row.UnitId.ToString("D")).Append(',').Append(Csv(row.Kind)).Append(',').Append(Csv(row.UnitKey)).Append(',').Append(Csv(row.PolicyKey)).Append(',')
                .Append(row.CutDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append("\r\n");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return MigrationErrors.State("Another hand-over took some of these units; try again.");
        }

        return new HandoverFileView(handoverId, $"handover-{handoverId}.csv", "CSV", pending.Count, csv.ToString(), [.. pending.Select(ToView)]);
    }

    public async Task<Result<HandoverUnitView>> ConfirmAsync(HandoverConfirmBody body, CancellationToken cancellationToken)
    {
        var evidence = body.EvidenceRef?.Trim() ?? string.Empty;
        if (body.Id is null || evidence.Length is 0 or > 100)
        {
            return Invalid("Give the unit id and an evidence reference of 1 to 100 characters.");
        }

        var legalEntity = LegalEntity;
        var row = await db.HandoverUnits.FirstOrDefaultAsync(u => u.LegalEntityId == legalEntity && u.UnitId == body.Id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return MigrationErrors.NotFound("The hand-over unit");
        }

        if (row.State == HandoverState.Confirmed)
        {
            return string.Equals(row.EvidenceRef, evidence, StringComparison.Ordinal)
                ? ToView(row)
                : MigrationErrors.State("The unit is already confirmed with different evidence.");
        }

        if (row.State != HandoverState.Handed)
        {
            return MigrationErrors.State("The unit has not been handed over yet.");
        }

        if (Refused([row.LegalStatus]) is { } refusal)
        {
            return refusal;
        }

        row.State = HandoverState.Confirmed;
        row.EvidenceRef = evidence;
        row.ConfirmedAt = clock.Now;
        row.ConfirmedBy = context.Actor.ToString();
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return MigrationErrors.State("The unit was changed by someone else; reload it.");
        }

        return ToView(row);
    }

    /// <summary>Production allows only Settled legal values (pitfall 36); anything else is refused there.</summary>
    private DomainError? Refused(IEnumerable<string> statuses) =>
        environment.IsProduction() && statuses.Any(s => !HandoverLegal.IsSettled(s))
            ? MigrationErrors.State("The bureau and fiscal hand-over values are legally Unverified (OQ-012); hand-off and confirmation are refused in Production until they are Settled.")
            : null;

    /// <summary>Quotes a CSV field and neutralises spreadsheet formulas.</summary>
    private static string Csv(string value)
    {
        var text = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
        return '"' + text.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';
    }

    private static HandoverUnitView ToView(HandoverUnitRow r) => new(
        r.UnitId, r.WaveId, r.Kind, r.UnitKey, r.PolicyKey, r.CutDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.State, r.LegalStatus, r.HandoverId, r.EvidenceRef,
        r.RegisteredAt.ToDateTimeOffset(), r.HandedAt?.ToDateTimeOffset(), r.ConfirmedAt?.ToDateTimeOffset());
}
