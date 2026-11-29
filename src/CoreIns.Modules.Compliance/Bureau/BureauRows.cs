using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.Bureau;

/// <summary>Fact types reported to the motor bureau (insured-vehicle register, REQ-CMP-002).</summary>
internal static class BureauFactTypes
{
    public const string Insured = "INSURED";
    public const string Changed = "CHANGED";
    public const string Cancelled = "CANCELLED";

    public static IReadOnlyList<string> All { get; } = [Insured, Changed, Cancelled];
}

/// <summary>States of a bureau fact: PENDING until transmitted (or queued when the adapter is down), then ACKNOWLEDGED or REJECTED; MANUAL_FILE while it sits in a manual file.</summary>
internal static class BureauFactStatuses
{
    public const string Pending = "PENDING";
    public const string Acknowledged = "ACKNOWLEDGED";
    public const string Rejected = "REJECTED";
    public const string ManualFile = "MANUAL_FILE";
    public const string NotRequired = "NOT_REQUIRED";
}

/// <summary>Transports of a fact: the bureau adapter port, or the interim manual file (OQ-017).</summary>
internal static class BureauTransports
{
    public const string Adapter = "ADAPTER";
    public const string ManualFile = "MANUAL_FILE";
}

/// <summary>Break kinds of the bureau reconciliation.</summary>
internal static class BureauBreakKinds
{
    public const string MissingAtBureau = "MISSING_AT_BUREAU";
    public const string MissingLocally = "MISSING_LOCALLY";
    public const string NotAcknowledged = "NOT_ACKNOWLEDGED";
    public const string Rejected = "REJECTED";
}

/// <summary>Plate normalisation shared by the bureau adapter and the migration hand-over import.</summary>
internal static class BureauPlate
{
    /// <summary>Upper case letters and digits only (no spaces, hyphens). TODO(hardening): the market pack's VEHICLE_PLATE scheme (GreekVehiclePlate) once CMP may call the IdValidator SPI.</summary>
    public static string Normalise(string? plate) => new string([.. (plate ?? string.Empty).Where(char.IsLetterOrDigit)]).ToUpperInvariant();
}

/// <summary>One insured-vehicle fact and its transmission state (cmp.bureau_fact). Unique per legal entity and source key, so a replayed event is one fact.</summary>
internal sealed class BureauFactRow
{
    public Guid FactId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid PolicyId { get; set; }

    public Guid? TermId { get; set; }

    public string PolicyNumber { get; set; } = string.Empty;

    /// <summary>Normalised plate.</summary>
    public string Plate { get; set; } = string.Empty;

    public string FactType { get; set; } = BureauFactTypes.Insured;

    public BusinessDate CoverStart { get; set; }

    public BusinessDate? CoverEnd { get; set; }

    /// <summary>Idempotency anchor: the originating event id, or the caller's key.</summary>
    public string SourceKey { get; set; } = string.Empty;

    public string Status { get; set; } = BureauFactStatuses.Pending;

    public string? Transport { get; set; }

    public string? BureauRef { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    public Instant RecordedAt { get; set; }

    public Instant? ReportedAt { get; set; }

    public Instant? AcknowledgedAt { get; set; }

    public Guid? ManualFileId { get; set; }
}

/// <summary>A generated manual file (interim transport, OQ-017). The layout is not legally verified, so Production refuses it.</summary>
internal sealed class BureauManualFileRow
{
    public Guid FileId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string FileNumber { get; set; } = string.Empty;

    public string Layout { get; set; } = BureauManualFiles.Layout;

    public string LegalStatus { get; set; } = "Unverified";

    public string Content { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public int FactCount { get; set; }

    /// <summary>GENERATED until every fact has a response, then RESPONDED.</summary>
    public string Status { get; set; } = BureauManualFiles.Generated;

    public Instant GeneratedAt { get; set; }

    public string GeneratedBy { get; set; } = string.Empty;

    public Instant? RespondedAt { get; set; }

    public string? ResponseSummary { get; set; }
}

internal static class BureauManualFiles
{
    public const string Layout = "MANUAL_FILE_V0";
    public const string Generated = "GENERATED";
    public const string Responded = "RESPONDED";
}

internal static class BureauMapping
{
    public static void MapBureau(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BureauFactRow>(entity =>
        {
            entity.ToTable("bureau_fact", table =>
            {
                table.HasCheckConstraint("ck_bureau_fact_status", "status IN ('PENDING','ACKNOWLEDGED','REJECTED','MANUAL_FILE','NOT_REQUIRED')");
                table.HasCheckConstraint("ck_bureau_fact_type", "fact_type IN ('INSURED','CHANGED','CANCELLED')");
            });
            entity.HasKey(e => e.FactId).HasName("pk_bureau_fact");
            entity.Property(e => e.FactId).HasColumnName("fact_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.TermId).HasColumnName("term_id");
            entity.Property(e => e.PolicyNumber).HasColumnName("policy_number");
            entity.Property(e => e.Plate).HasColumnName("plate");
            entity.Property(e => e.FactType).HasColumnName("fact_type");
            entity.Property(e => e.CoverStart).HasColumnName("cover_start");
            entity.Property(e => e.CoverEnd).HasColumnName("cover_end");
            entity.Property(e => e.SourceKey).HasColumnName("source_key");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Transport).HasColumnName("transport");
            entity.Property(e => e.BureauRef).HasColumnName("bureau_ref");
            entity.Property(e => e.Attempts).HasColumnName("attempts");
            entity.Property(e => e.LastError).HasColumnName("last_error");
            entity.Property(e => e.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz");
            entity.Property(e => e.ReportedAt).HasColumnName("reported_at").HasColumnType("timestamptz");
            entity.Property(e => e.AcknowledgedAt).HasColumnName("acknowledged_at").HasColumnType("timestamptz");
            entity.Property(e => e.ManualFileId).HasColumnName("manual_file_id");
            entity.HasIndex(e => new { e.LegalEntityId, e.SourceKey }).IsUnique().HasDatabaseName("ux_bureau_fact_source");
            entity.HasIndex(e => new { e.LegalEntityId, e.PolicyId }).HasDatabaseName("ix_bureau_fact_policy");
            entity.HasIndex(e => new { e.LegalEntityId, e.Plate }).HasDatabaseName("ix_bureau_fact_plate");
            entity.HasIndex(e => e.ManualFileId).HasDatabaseName("ix_bureau_fact_manual_file");
        });

        modelBuilder.Entity<BureauManualFileRow>(entity =>
        {
            entity.ToTable("bureau_manual_file", table =>
            {
                table.HasCheckConstraint("ck_bureau_manual_file_status", "status IN ('GENERATED','RESPONDED')");
            });
            entity.HasKey(e => e.FileId).HasName("pk_bureau_manual_file");
            entity.Property(e => e.FileId).HasColumnName("file_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.FileNumber).HasColumnName("file_number");
            entity.Property(e => e.Layout).HasColumnName("layout");
            entity.Property(e => e.LegalStatus).HasColumnName("legal_status");
            entity.Property(e => e.Content).HasColumnName("content");
            entity.Property(e => e.ContentHash).HasColumnName("content_hash");
            entity.Property(e => e.FactCount).HasColumnName("fact_count");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.GeneratedAt).HasColumnName("generated_at").HasColumnType("timestamptz");
            entity.Property(e => e.GeneratedBy).HasColumnName("generated_by");
            entity.Property(e => e.RespondedAt).HasColumnName("responded_at").HasColumnType("timestamptz");
            entity.Property(e => e.ResponseSummary).HasColumnName("response_summary").HasColumnType("jsonb");
            entity.HasIndex(e => new { e.LegalEntityId, e.FileNumber }).IsUnique().HasDatabaseName("ux_bureau_manual_file_number");
        });
    }
}
