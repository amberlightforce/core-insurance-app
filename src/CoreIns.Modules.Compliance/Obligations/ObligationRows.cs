using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.Obligations;

/// <summary>An obligation of the register (cmp.obligation, BO-CMP-13, REQ-CMP-006): a legal duty traced to requirements, controls and clocks.</summary>
internal sealed class ObligationRow
{
    public LegalEntityId LegalEntityId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? OwnerRole { get; set; }

    public string? Jurisdiction { get; set; }

    /// <summary>DRAFT, ACTIVE or RETIRED.</summary>
    public string Status { get; set; } = string.Empty;

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public int RecordVersion { get; set; }
}

/// <summary>Trace link from an obligation to a requirement, business rule, NFR, clock, pack rule or control (cmp.obligation_link).</summary>
internal sealed class ObligationLinkRow
{
    public LegalEntityId LegalEntityId { get; set; }

    public string ObligationCode { get; set; } = string.Empty;

    public string TargetType { get; set; } = string.Empty;

    public string TargetId { get; set; } = string.Empty;

    public string? TargetMoscow { get; set; }

    public string? TargetPhase { get; set; }

    /// <summary>False once the link was removed from the obligation (end-dated; the application role cannot DELETE).</summary>
    public bool Active { get; set; } = true;
}

/// <summary>A control of the register (cmp.control): what the company does to meet requirements. Evidence points at controls.</summary>
internal sealed class ControlRow
{
    public LegalEntityId LegalEntityId { get; set; }

    public string ControlId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? OwnerRole { get; set; }

    public string Frequency { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string[] RequirementIds { get; set; } = [];

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

/// <summary>A regulatory change item awaiting or past assessment (cmp.regulatory_change).</summary>
internal sealed class RegulatoryChangeRow
{
    public Guid ChangeId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public string? Reference { get; set; }

    public string? Summary { get; set; }

    public string? EffectiveDate { get; set; }

    public string? Jurisdiction { get; set; }

    /// <summary>NEW, IN_ASSESSMENT, ASSESSED or NOT_APPLICABLE.</summary>
    public string Status { get; set; } = string.Empty;

    public string? ImpactLevel { get; set; }

    public string? Assessment { get; set; }

    public string[] ObligationCodes { get; set; } = [];

    public string RaisedBy { get; set; } = string.Empty;

    public Instant RaisedAt { get; set; }

    public string? AssessedBy { get; set; }

    public Instant? AssessedAt { get; set; }

    public int RecordVersion { get; set; }
}

internal static class ObligationMapping
{
    public static void MapObligations(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ObligationRow>(entity =>
        {
            entity.ToTable("obligation", table =>
            {
                table.HasCheckConstraint("ck_obligation_status", "status IN ('DRAFT','ACTIVE','RETIRED')");
                table.HasCheckConstraint("ck_obligation_record_version", "record_version >= 1");
            });
            entity.HasKey(e => new { e.LegalEntityId, e.Code }).HasName("pk_obligation");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(64);
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(300);
            entity.Property(e => e.Source).HasColumnName("source").HasMaxLength(500);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(4000);
            entity.Property(e => e.OwnerRole).HasColumnName("owner_role").HasMaxLength(100);
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasMaxLength(64);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
        });

        modelBuilder.Entity<ObligationLinkRow>(entity =>
        {
            entity.ToTable("obligation_link", table =>
                table.HasCheckConstraint("ck_obligation_link_type", "target_type IN ('REQ','BR','NFR','CLOCK','PACK_RULE','CONTROL')"));
            entity.HasKey(e => new { e.LegalEntityId, e.ObligationCode, e.TargetType, e.TargetId }).HasName("pk_obligation_link");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ObligationCode).HasColumnName("obligation_code").HasMaxLength(64);
            entity.Property(e => e.TargetType).HasColumnName("target_type").HasMaxLength(16);
            entity.Property(e => e.TargetId).HasColumnName("target_id").HasMaxLength(64);
            entity.Property(e => e.TargetMoscow).HasColumnName("target_moscow").HasMaxLength(8);
            entity.Property(e => e.TargetPhase).HasColumnName("target_phase").HasMaxLength(32);
            entity.Property(e => e.Active).HasColumnName("active").HasDefaultValue(true);
            entity.HasIndex(e => new { e.LegalEntityId, e.TargetType, e.TargetId }).HasDatabaseName("ix_obligation_link_target");
        });

        modelBuilder.Entity<ControlRow>(entity =>
        {
            entity.ToTable("control", table =>
                table.HasCheckConstraint("ck_control_frequency", "frequency IN ('CONTINUOUS','MONTHLY','QUARTERLY','ANNUAL','ON_EVENT')"));
            entity.HasKey(e => new { e.LegalEntityId, e.ControlId }).HasName("pk_control");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ControlId).HasColumnName("control_id").HasMaxLength(64);
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(300);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(4000);
            entity.Property(e => e.OwnerRole).HasColumnName("owner_role").HasMaxLength(100);
            entity.Property(e => e.Frequency).HasColumnName("frequency").HasMaxLength(16);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
            entity.Property(e => e.RequirementIds).HasColumnName("requirement_ids").HasColumnType("text[]");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        });

        modelBuilder.Entity<RegulatoryChangeRow>(entity =>
        {
            entity.ToTable("regulatory_change", table =>
            {
                table.HasCheckConstraint("ck_regulatory_change_status", "status IN ('NEW','IN_ASSESSMENT','ASSESSED','NOT_APPLICABLE')");
                table.HasCheckConstraint("ck_regulatory_change_record_version", "record_version >= 1");
            });
            entity.HasKey(e => e.ChangeId).HasName("pk_regulatory_change");
            entity.Property(e => e.ChangeId).HasColumnName("change_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(300);
            entity.Property(e => e.Source).HasColumnName("source").HasMaxLength(500);
            entity.Property(e => e.Reference).HasColumnName("reference").HasMaxLength(200);
            entity.Property(e => e.Summary).HasColumnName("summary").HasMaxLength(4000);
            entity.Property(e => e.EffectiveDate).HasColumnName("effective_date").HasMaxLength(10);
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasMaxLength(64);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
            entity.Property(e => e.ImpactLevel).HasColumnName("impact_level").HasMaxLength(8);
            entity.Property(e => e.Assessment).HasColumnName("assessment").HasMaxLength(4000);
            entity.Property(e => e.ObligationCodes).HasColumnName("obligation_codes").HasColumnType("text[]");
            entity.Property(e => e.RaisedBy).HasColumnName("raised_by");
            entity.Property(e => e.RaisedAt).HasColumnName("raised_at").HasColumnType("timestamptz");
            entity.Property(e => e.AssessedBy).HasColumnName("assessed_by");
            entity.Property(e => e.AssessedAt).HasColumnName("assessed_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => new { e.LegalEntityId, e.Status, e.RaisedAt }).HasDatabaseName("ix_regulatory_change_status");
        });
    }
}
