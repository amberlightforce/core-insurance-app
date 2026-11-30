using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.Evidence;

/// <summary>One piece of evidence that a control satisfies a requirement (cmp.evidence, BO-CMP-12). Append only.</summary>
internal sealed class EvidenceRow
{
    public Guid EvidenceId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string RequirementId { get; set; } = string.Empty;

    public string ControlId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string EvidenceType { get; set; } = string.Empty;

    public string? ContentRef { get; set; }

    public string? ContentHash { get; set; }

    public Instant? CollectedAt { get; set; }

    public string? Note { get; set; }

    /// <summary>Hash of requirement, control, type and the artefact identity: the same artefact is stored once per requirement and control.</summary>
    public string DedupeKey { get; set; } = string.Empty;

    public string SubmittedBy { get; set; } = string.Empty;

    public Instant SubmittedAt { get; set; }
}

/// <summary>Maps a legacy record of a CMP import to the record it created (cmp.import_ledger): the key that makes a rerun idempotent.</summary>
internal sealed class ImportLedgerRow
{
    public LegalEntityId LegalEntityId { get; set; }

    public string ObjectType { get; set; } = string.Empty;

    public string LegacyId { get; set; } = string.Empty;

    public Guid CoreId { get; set; }

    public Guid BatchId { get; set; }

    public Instant ImportedAt { get; set; }
}

internal static class EvidenceMapping
{
    public static void MapEvidence(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EvidenceRow>(entity =>
        {
            entity.ToTable("evidence");
            entity.HasKey(e => e.EvidenceId).HasName("pk_evidence");
            entity.Property(e => e.EvidenceId).HasColumnName("evidence_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.RequirementId).HasColumnName("requirement_id");
            entity.Property(e => e.ControlId).HasColumnName("control_id");
            entity.Property(e => e.Title).HasColumnName("title");
            entity.Property(e => e.EvidenceType).HasColumnName("evidence_type");
            entity.Property(e => e.ContentRef).HasColumnName("content_ref");
            entity.Property(e => e.ContentHash).HasColumnName("content_hash");
            entity.Property(e => e.CollectedAt).HasColumnName("collected_at").HasColumnType("timestamptz");
            entity.Property(e => e.Note).HasColumnName("note");
            entity.Property(e => e.DedupeKey).HasColumnName("dedupe_key");
            entity.Property(e => e.SubmittedBy).HasColumnName("submitted_by");
            entity.Property(e => e.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.DedupeKey }).IsUnique().HasDatabaseName("ux_evidence_dedupe");
            entity.HasIndex(e => new { e.LegalEntityId, e.RequirementId, e.ControlId }).HasDatabaseName("ix_evidence_requirement_control");
        });

        modelBuilder.Entity<ImportLedgerRow>(entity =>
        {
            entity.ToTable("import_ledger");
            entity.HasKey(e => new { e.LegalEntityId, e.ObjectType, e.LegacyId }).HasName("pk_import_ledger");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ObjectType).HasColumnName("object_type");
            entity.Property(e => e.LegacyId).HasColumnName("legacy_id");
            entity.Property(e => e.CoreId).HasColumnName("core_id");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.ImportedAt).HasColumnName("imported_at").HasColumnType("timestamptz");
        });
    }
}
