using CoreIns.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Persistence;

/// <summary><c>fin.close_evidence_pack</c>: the register of a sealed close evidence pack (BO-FIN-05). The bytes are in the document archive (<see cref="ArchiveId"/>); the hash is theirs. Insert-only.</summary>
internal sealed class EvidencePackRow
{
    public Guid PackId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string PeriodCode { get; set; } = string.Empty;

    public Guid ArchiveId { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public int SizeBytes { get; set; }

    /// <summary>JSON list of the files in the archive with their hashes and row counts.</summary>
    public string Entries { get; set; } = "[]";

    public string? Reason { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

internal static class EvidencePackModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<EvidencePackRow>(e =>
        {
            e.ToTable("close_evidence_pack", t =>
            {
                t.HasCheckConstraint("ck_close_evidence_pack_hash", "sha256 ~ '^[0-9a-f]{64}$'");
                t.HasCheckConstraint("ck_close_evidence_pack_period", "period_code ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
            });
            e.HasKey(r => r.PackId).HasName("pk_close_evidence_pack");
            e.Property(r => r.PackId).HasColumnName("pack_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.PeriodCode).HasColumnName("period_code");
            e.Property(r => r.ArchiveId).HasColumnName("archive_id");
            e.Property(r => r.FileName).HasColumnName("file_name");
            e.Property(r => r.ContentType).HasColumnName("content_type");
            e.Property(r => r.Sha256).HasColumnName("sha256");
            e.Property(r => r.SizeBytes).HasColumnName("size_bytes");
            e.Property(r => r.Entries).HasColumnName("entries").HasColumnType("jsonb");
            e.Property(r => r.Reason).HasColumnName("reason");
            e.Property(r => r.CreatedBy).HasColumnName("created_by");
            e.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.PeriodCode, r.Sha256 }).IsUnique().HasDatabaseName("ux_close_evidence_pack_hash");
        });
    }
}
