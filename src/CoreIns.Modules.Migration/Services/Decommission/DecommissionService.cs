using System.Globalization;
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
using Npgsql;

namespace CoreIns.Modules.Migration.Services.Decommission;

internal static class DecommissionCode
{
    public const string NoLegacyMastered = "NO_LEGACY_MASTERED";
    public const string WavesClosedAndSigned = "WAVES_CLOSED_AND_SIGNED";
    public const string ArchiveVerified = "ARCHIVE_VERIFIED";
    public const string RegulatoryReportsFiled = "REGULATORY_REPORTS_FILED";
    public const string DoraExitPlanExecuted = "DORA_EXIT_PLAN_EXECUTED";
    public const string LegacyReadOnlyVerified = "LEGACY_READ_ONLY_VERIFIED";
    public const string LicencesTerminated = "LICENCES_TERMINATED";
    public const string InfrastructureDecommissioned = "INFRASTRUCTURE_DECOMMISSIONED";
    public const string InterfacesClosed = "INTERFACES_CLOSED";
    public const string CredentialsRevoked = "CREDENTIALS_REVOKED";

    /// <summary>Stored when the decommissioning is confirmed; not a checklist step.</summary>
    public const string Confirmed = "DECOMMISSION_CONFIRMED";

    /// <summary>Prerequisites the system cannot see; a person attests them with evidence.</summary>
    public static readonly string[] AttestedPrerequisites = [RegulatoryReportsFiled, DoraExitPlanExecuted, LegacyReadOnlyVerified];

    /// <summary>Shut-down tasks, attested only after the decommissioning is confirmed.</summary>
    public static readonly string[] Shutdown = [LicencesTerminated, InfrastructureDecommissioned, InterfacesClosed, CredentialsRevoked];
}

/// <summary><c>mig.decommission_task</c>: one attested step (or the confirmation) of the legacy decommissioning. Insert-only; one row per step and legal entity.</summary>
internal sealed class DecommissionTaskRow
{
    public Guid TaskId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string? EvidenceRef { get; set; }

    public string AttestedBy { get; set; } = string.Empty;

    public Instant AttestedAt { get; set; }
}

internal static class DecommissionModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<DecommissionTaskRow>(e =>
        {
            e.ToTable("decommission_task");
            e.HasKey(r => r.TaskId).HasName("pk_decommission_task");
            e.Property(r => r.TaskId).HasColumnName("task_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.Code).HasColumnName("code");
            e.Property(r => r.EvidenceRef).HasColumnName("evidence_ref");
            e.Property(r => r.AttestedBy).HasColumnName("attested_by");
            e.Property(r => r.AttestedAt).HasColumnName("attested_at").HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.Code }).IsUnique().HasDatabaseName("ux_decommission_task_code");
        });
    }
}

internal sealed record DecommissionAttestBody(string? Code, string? EvidenceRef);

internal sealed record DecommissionConfirmBody(string? EvidenceRef);

internal sealed record DecommissionItemView(
    string Code, string Phase, string Source, bool Met, int? Remaining, string Detail, string? EvidenceRef, string? AttestedBy, DateTimeOffset? AttestedAt);

internal sealed record DecommissionChecklistView(
    bool Ready, bool Decommissioned, string? ConfirmedBy, DateTimeOffset? ConfirmedAt, DateTimeOffset GeneratedAt, IReadOnlyList<DecommissionItemView> Items);

/// <summary>
/// Legacy decommissioning checklist (BO-MIG-15, REQ-MIG-039, REQ-MIG-193, REQ-MIG-201). Fails closed: the decommissioning can be confirmed only when no object is still
/// mastered by legacy, every wave is closed (a wave closes only with a signed reconciliation), every sealed archive copy is verified, and the reports, the DORA exit
/// plan and the legacy read-only period are attested with evidence. A second person confirms: whoever attested a prerequisite cannot. The shut-down tasks follow the
/// confirmation. Nothing is executed in any legacy system.
/// </summary>
internal sealed class DecommissionService(MigrationDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    private const int MaxEvidence = 100;

    private LegalEntityId LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static DomainError Invalid(string detail) => DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, detail);

    public async Task<Result<DecommissionChecklistView>> ChecklistAsync(CancellationToken cancellationToken) =>
        await BuildAsync(LegalEntity, cancellationToken).ConfigureAwait(false);

    private async Task<DecommissionChecklistView> BuildAsync(LegalEntityId legalEntity, CancellationToken cancellationToken)
    {
        var now = clock.Now.ToDateTimeOffset();
        var today = new BusinessDate(DateOnly.FromDateTime(now.UtcDateTime));
        var tasks = await db.DecommissionTasks.AsNoTracking().Where(t => t.LegalEntityId == legalEntity).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byCode = tasks.ToDictionary(t => t.Code, StringComparer.Ordinal);

        var legacyRoutes = await db.Routes.AsNoTracking().CountAsync(
            r => r.LegalEntityId == legalEntity && r.ValidFrom <= today && (r.ValidTo == null || r.ValidTo > today) && r.MasterState != RouteState.Core, cancellationToken).ConfigureAwait(false);
        var legacyTerms = await db.WaveTerms.AsNoTracking().CountAsync(
            t => t.LegalEntityId == legalEntity && (t.State == TermState.Planned || t.State == TermState.Offered), cancellationToken).ConfigureAwait(false);
        var legacy = legacyRoutes + legacyTerms;

        var waves = await db.Waves.AsNoTracking().Where(w => w.LegalEntityId == legalEntity).Select(w => w.Status).ToListAsync(cancellationToken).ConfigureAwait(false);
        var openWaves = waves.Count(s => s != WaveStatus.Closed);

        var unverified = await db.ArchiveDocuments.AsNoTracking().CountAsync(d => d.LegalEntityId == legalEntity && d.VerifiedOk != true, cancellationToken).ConfigureAwait(false);
        var archived = await db.ArchiveDocuments.AsNoTracking().CountAsync(d => d.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);

        var items = new List<DecommissionItemView>
        {
            new(DecommissionCode.NoLegacyMastered, "PREREQUISITE", "SYSTEM", legacy == 0, legacy,
                legacy == 0 ? "No object is mastered by legacy." : $"{legacyRoutes} routed object(s) not mastered by the core and {legacyTerms} planned or offered term(s) are still with legacy.", null, null, null),
            new(DecommissionCode.WavesClosedAndSigned, "PREREQUISITE", "SYSTEM", waves.Count > 0 && openWaves == 0, waves.Count == 0 ? 1 : openWaves,
                waves.Count == 0 ? "No wave has run." : openWaves == 0 ? "Every wave is closed with a signed reconciliation." : $"{openWaves} wave(s) are not closed.", null, null, null),
            new(DecommissionCode.ArchiveVerified, "PREREQUISITE", "SYSTEM", unverified == 0, unverified,
                unverified == 0 ? $"{archived} archived object(s), all verified against their hash." : $"{unverified} of {archived} archived object(s) are not verified.", null, null, null),
        };
        items.AddRange(DecommissionCode.AttestedPrerequisites.Select(c => Attested(c, "PREREQUISITE", byCode)));
        var decision = byCode.GetValueOrDefault(DecommissionCode.Confirmed);
        items.AddRange(DecommissionCode.Shutdown.Select(c => Attested(c, "SHUTDOWN", byCode)));

        var ready = items.Where(i => i.Phase == "PREREQUISITE").All(i => i.Met);
        return new DecommissionChecklistView(ready, decision is not null, decision?.AttestedBy, decision?.AttestedAt.ToDateTimeOffset(), now, items);
    }

    private static DecommissionItemView Attested(string code, string phase, Dictionary<string, DecommissionTaskRow> byCode) =>
        byCode.TryGetValue(code, out var t)
            ? new DecommissionItemView(code, phase, "ATTESTED", true, null, "Attested with evidence.", t.EvidenceRef, t.AttestedBy, t.AttestedAt.ToDateTimeOffset())
            : new DecommissionItemView(code, phase, "ATTESTED", false, null, "Not attested yet.", null, null, null);

    public async Task<Result<DecommissionChecklistView>> AttestAsync(DecommissionAttestBody body, CancellationToken cancellationToken)
    {
        var code = body.Code?.Trim().ToUpperInvariant() ?? string.Empty;
        var evidence = body.EvidenceRef?.Trim() ?? string.Empty;
        var shutdown = DecommissionCode.Shutdown.Contains(code);
        if ((!shutdown && !DecommissionCode.AttestedPrerequisites.Contains(code)) || evidence.Length is 0 or > MaxEvidence)
        {
            return Invalid("Give a step code that is attested (REGULATORY_REPORTS_FILED, DORA_EXIT_PLAN_EXECUTED, LEGACY_READ_ONLY_VERIFIED, LICENCES_TERMINATED, INFRASTRUCTURE_DECOMMISSIONED, INTERFACES_CLOSED or CREDENTIALS_REVOKED) and an evidence reference of 1 to 100 characters.");
        }

        var legalEntity = LegalEntity;
        var existing = await db.DecommissionTasks.AsNoTracking().Where(t => t.LegalEntityId == legalEntity && (t.Code == code || t.Code == DecommissionCode.Confirmed)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var confirmed = existing.Any(t => t.Code == DecommissionCode.Confirmed);
        if (shutdown && !confirmed)
        {
            return MigrationErrors.State("The shut-down tasks follow the decommissioning decision; confirm the decommissioning first.");
        }

        if (!shutdown && confirmed)
        {
            return MigrationErrors.State("The decommissioning is already confirmed; its prerequisites cannot be changed.");
        }

        var current = existing.FirstOrDefault(t => t.Code == code);
        if (current is not null)
        {
            return string.Equals(current.EvidenceRef, evidence, StringComparison.Ordinal)
                ? await BuildAsync(legalEntity, cancellationToken).ConfigureAwait(false)
                : MigrationErrors.State("The step is already attested with different evidence.");
        }

        db.DecommissionTasks.Add(Row(legalEntity, code, evidence));
        return await SaveAsync(legalEntity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<DecommissionChecklistView>> ConfirmAsync(DecommissionConfirmBody body, CancellationToken cancellationToken)
    {
        var evidence = body.EvidenceRef?.Trim();
        if (evidence is { Length: > MaxEvidence })
        {
            return Invalid("The evidence reference is at most 100 characters.");
        }

        var legalEntity = LegalEntity;
        var view = await BuildAsync(legalEntity, cancellationToken).ConfigureAwait(false);
        if (view.Decommissioned)
        {
            return view;
        }

        if (!view.Ready)
        {
            var open = view.Items.Where(i => i.Phase == "PREREQUISITE" && !i.Met)
                .Select(i => i.Remaining is { } n ? $"{i.Code} ({n.ToString(CultureInfo.InvariantCulture)} remaining)" : i.Code);
            return DomainError.Of(ModuleCode.MIG, MigrationErrors.DecommissionBlocked, "The legacy system cannot be decommissioned yet. Open: " + string.Join(", ", open) + ".");
        }

        var actor = context.Actor.ToString();
        var attestors = await db.DecommissionTasks.AsNoTracking()
            .Where(t => t.LegalEntityId == legalEntity && DecommissionCode.AttestedPrerequisites.Contains(t.Code)).Select(t => t.AttestedBy).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (attestors.Contains(actor, StringComparer.Ordinal))
        {
            return DomainError.Of(ModuleCode.MIG, MigrationErrors.DecommissionSod, "Someone who attested a prerequisite cannot confirm the decommissioning; a second person decides.");
        }

        db.DecommissionTasks.Add(Row(legalEntity, DecommissionCode.Confirmed, evidence));
        return await SaveAsync(legalEntity, cancellationToken).ConfigureAwait(false);
    }

    private DecommissionTaskRow Row(LegalEntityId legalEntity, string code, string? evidence) => new()
    {
        TaskId = Guid.CreateVersion7(), LegalEntityId = legalEntity, Code = code, EvidenceRef = evidence, AttestedBy = context.Actor.ToString(), AttestedAt = clock.Now,
    };

    private async Task<Result<DecommissionChecklistView>> SaveAsync(LegalEntityId legalEntity, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent attestation of the same step won; the step is recorded, show the checklist.
            db.ChangeTracker.Clear();
        }

        return await BuildAsync(legalEntity, cancellationToken).ConfigureAwait(false);
    }
}
