using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.Taxonomy;

/// <summary>Taxonomy states: IMPORTED (stored, not usable), ACTIVE (usable for its reference periods), RETIRED.</summary>
internal static class TaxonomyStatuses
{
    public const string Imported = "IMPORTED";
    public const string Active = "ACTIVE";
    public const string Retired = "RETIRED";
}

/// <summary>Legal status of a taxonomy package (D-USR-19). Import always starts Unverified; only a legal opinion may settle it and no endpoint does so yet.</summary>
internal static class TaxonomyLegalStatuses
{
    public const string Unverified = "Unverified";
    public const string PendingOpinion = "PendingOpinion";
    public const string Settled = "Settled";
}

/// <summary>A taxonomy package version (cmp.taxonomy_package, BO-CMP-11). The package file is also stored through the DOC archive.</summary>
internal sealed class TaxonomyRow
{
    public Guid TaxonomyId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string PackageCode { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    /// <summary>XML namespace of the concepts.</summary>
    public string Namespace { get; set; } = string.Empty;

    /// <summary>Namespace prefix used in rendered instances.</summary>
    public string Prefix { get; set; } = string.Empty;

    public string Status { get; set; } = TaxonomyStatuses.Imported;

    public string LegalStatus { get; set; } = TaxonomyLegalStatuses.Unverified;

    /// <summary>Submission period labels this version applies to.</summary>
    public string[] ReferencePeriods { get; set; } = [];

    /// <summary>The data points (JSON array of code, concept, type, required).</summary>
    public string DataPoints { get; set; } = "[]";

    public int DataPointCount { get; set; }

    public Guid ArchiveId { get; set; }

    public string PackageHash { get; set; } = string.Empty;

    public string ImportedBy { get; set; } = string.Empty;

    /// <summary>Actor keys (actor and principal) at import: none of them may activate.</summary>
    public string[] ImportedByKeys { get; set; } = [];

    public Instant ImportedAt { get; set; }

    public string? ActivatedBy { get; set; }

    public Instant? ActivatedAt { get; set; }

    public int RecordVersion { get; set; }
}

/// <summary>A rendered XBRL instance of a submission (cmp.xbrl_instance); the bytes live in the DOC archive.</summary>
internal sealed class XbrlInstanceRow
{
    public Guid InstanceId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid SubmissionId { get; set; }

    public Guid TaxonomyId { get; set; }

    public Guid ArchiveId { get; set; }

    public string InstanceHash { get; set; } = string.Empty;

    public int FactCount { get; set; }

    public string RenderedBy { get; set; } = string.Empty;

    public Instant RenderedAt { get; set; }
}

internal static class TaxonomyMapping
{
    public static void MapTaxonomy(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TaxonomyRow>(entity =>
        {
            entity.ToTable("taxonomy_package", table =>
            {
                table.HasCheckConstraint("ck_taxonomy_package_status", "status IN ('IMPORTED','ACTIVE','RETIRED')");
                table.HasCheckConstraint("ck_taxonomy_package_legal_status", "legal_status IN ('Unverified','PendingOpinion','Settled')");
                table.HasCheckConstraint("ck_taxonomy_package_record_version", "record_version >= 1");
            });
            entity.HasKey(e => e.TaxonomyId).HasName("pk_taxonomy_package");
            entity.Property(e => e.TaxonomyId).HasColumnName("taxonomy_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PackageCode).HasColumnName("package_code").HasMaxLength(64);
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(200);
            entity.Property(e => e.Version).HasColumnName("version").HasMaxLength(32);
            entity.Property(e => e.Namespace).HasColumnName("namespace").HasMaxLength(300);
            entity.Property(e => e.Prefix).HasColumnName("prefix").HasMaxLength(32);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
            entity.Property(e => e.LegalStatus).HasColumnName("legal_status").HasMaxLength(16);
            entity.Property(e => e.ReferencePeriods).HasColumnName("reference_periods").HasColumnType("text[]");
            entity.Property(e => e.DataPoints).HasColumnName("data_points").HasColumnType("jsonb");
            entity.Property(e => e.DataPointCount).HasColumnName("data_point_count");
            entity.Property(e => e.ArchiveId).HasColumnName("archive_id");
            entity.Property(e => e.PackageHash).HasColumnName("package_hash").HasMaxLength(64);
            entity.Property(e => e.ImportedBy).HasColumnName("imported_by");
            entity.Property(e => e.ImportedByKeys).HasColumnName("imported_by_keys").HasColumnType("text[]");
            entity.Property(e => e.ImportedAt).HasColumnName("imported_at").HasColumnType("timestamptz");
            entity.Property(e => e.ActivatedBy).HasColumnName("activated_by");
            entity.Property(e => e.ActivatedAt).HasColumnName("activated_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => new { e.LegalEntityId, e.PackageCode, e.Version }).IsUnique().HasDatabaseName("ux_taxonomy_package_version");
        });

        modelBuilder.Entity<XbrlInstanceRow>(entity =>
        {
            entity.ToTable("xbrl_instance");
            entity.HasKey(e => e.InstanceId).HasName("pk_xbrl_instance");
            entity.Property(e => e.InstanceId).HasColumnName("instance_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.SubmissionId).HasColumnName("submission_id");
            entity.Property(e => e.TaxonomyId).HasColumnName("taxonomy_id");
            entity.Property(e => e.ArchiveId).HasColumnName("archive_id");
            entity.Property(e => e.InstanceHash).HasColumnName("instance_hash").HasMaxLength(64);
            entity.Property(e => e.FactCount).HasColumnName("fact_count");
            entity.Property(e => e.RenderedBy).HasColumnName("rendered_by");
            entity.Property(e => e.RenderedAt).HasColumnName("rendered_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.SubmissionId }).HasDatabaseName("ix_xbrl_instance_submission");
        });
    }
}
