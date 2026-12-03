using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Migration.Services.Archive;

/// <summary>Retention classes of archived legacy objects (BO-MIG-15, REQ-MIG-197). The years are placeholders and Unverified (OI-MIG-06, NFR-MIG-023).</summary>
internal static class ArchiveRetention
{
    public const string ClaimClosed = "CLAIM_CLOSED";
    public const string PolicyExpired = "POLICY_EXPIRED";
    public const string QuoteLapsed = "QUOTE_LAPSED";

    public const string LegalUnverified = "UNVERIFIED";

    // TODO(hardening): load the years from the Greece pack retention schedule (XMR-D-259) once settled; these are placeholders.
    public static readonly IReadOnlyDictionary<string, int> Years = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [ClaimClosed] = 10,
        [PolicyExpired] = 10,
        [QuoteLapsed] = 3,
    };
}

/// <summary><c>mig.archive_document</c>: one sealed legacy object kept read-only. The values live in the document archive; this row keeps the key, the field names and the hash. Never deleted.</summary>
internal sealed class ArchiveDocumentRow
{
    public Guid DocumentId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string ModuleName { get; set; } = string.Empty;

    public string ObjectType { get; set; } = string.Empty;

    public string LegacyKey { get; set; } = string.Empty;

    public Guid? PartyId { get; set; }

    public string RetentionClass { get; set; } = string.Empty;

    public DateOnly ClosedOn { get; set; }

    public DateOnly RetentionEnd { get; set; }

    public string RetentionLegalStatus { get; set; } = ArchiveRetention.LegalUnverified;

    public Guid ArchiveId { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    /// <summary>JSON array of the field names of the sealed record.</summary>
    public string FieldNames { get; set; } = "[]";

    public Instant LoadedAt { get; set; }

    public string LoadedBy { get; set; } = string.Empty;

    public Instant? VerifiedAt { get; set; }

    public bool? VerifiedOk { get; set; }
}

/// <summary><c>mig.archive_note</c>: a rectification note of a data subject (Art. 16). It never alters the sealed copies; it is read next to them. Insert-only.</summary>
internal sealed class ArchiveNoteRow
{
    public Guid NoteId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid DsarId { get; set; }

    public Guid TaskId { get; set; }

    public Guid PartyId { get; set; }

    public string Note { get; set; } = string.Empty;

    public int RecordCount { get; set; }

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}

internal static class ArchiveModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ArchiveDocumentRow>(e =>
        {
            e.ToTable("archive_document", t =>
            {
                t.HasCheckConstraint("ck_archive_document_class", "retention_class IN ('CLAIM_CLOSED','POLICY_EXPIRED','QUOTE_LAPSED')");
                t.HasCheckConstraint("ck_archive_document_legal", "retention_legal_status IN ('UNVERIFIED','PENDING_OPINION','SETTLED')");
            });
            e.HasKey(r => r.DocumentId).HasName("pk_archive_document");
            e.Property(r => r.DocumentId).HasColumnName("document_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.ModuleName).HasColumnName("module");
            e.Property(r => r.ObjectType).HasColumnName("object_type");
            e.Property(r => r.LegacyKey).HasColumnName("legacy_key");
            e.Property(r => r.PartyId).HasColumnName("party_id");
            e.Property(r => r.RetentionClass).HasColumnName("retention_class");
            e.Property(r => r.ClosedOn).HasColumnName("closed_on");
            e.Property(r => r.RetentionEnd).HasColumnName("retention_end");
            e.Property(r => r.RetentionLegalStatus).HasColumnName("retention_legal_status");
            e.Property(r => r.ArchiveId).HasColumnName("archive_id");
            e.Property(r => r.ContentHash).HasColumnName("content_hash");
            e.Property(r => r.FieldNames).HasColumnName("field_names").HasColumnType("jsonb");
            e.Property(r => r.LoadedAt).HasColumnName("loaded_at").HasColumnType("timestamptz");
            e.Property(r => r.LoadedBy).HasColumnName("loaded_by");
            e.Property(r => r.VerifiedAt).HasColumnName("verified_at").HasColumnType("timestamptz");
            e.Property(r => r.VerifiedOk).HasColumnName("verified_ok");
            e.HasIndex(r => new { r.LegalEntityId, r.ModuleName, r.ObjectType, r.LegacyKey }).IsUnique().HasDatabaseName("ux_archive_document_key");
            e.HasIndex(r => r.PartyId).HasDatabaseName("ix_archive_document_party");
        });

        model.Entity<ArchiveNoteRow>(e =>
        {
            e.ToTable("archive_note");
            e.HasKey(r => r.NoteId).HasName("pk_archive_note");
            e.Property(r => r.NoteId).HasColumnName("note_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.DsarId).HasColumnName("dsar_id");
            e.Property(r => r.TaskId).HasColumnName("task_id");
            e.Property(r => r.PartyId).HasColumnName("party_id");
            e.Property(r => r.Note).HasColumnName("note");
            e.Property(r => r.RecordCount).HasColumnName("record_count");
            e.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.Property(r => r.CreatedBy).HasColumnName("created_by");
            e.HasIndex(r => new { r.LegalEntityId, r.DsarId, r.TaskId, r.PartyId }).IsUnique().HasDatabaseName("ux_archive_note_task");
            e.HasIndex(r => r.PartyId).HasDatabaseName("ix_archive_note_party");
        });
    }
}

internal sealed record ArchiveLoadItemBody(string? Module, string? ObjectType, string? LegacyKey, string? RetentionClass, string? ClosedOn, Guid? PartyId, System.Text.Json.JsonElement? Data);

internal sealed record ArchiveLoadBody(IReadOnlyList<ArchiveLoadItemBody>? Items);

internal sealed record ArchiveLoadOutcomeView(string Module, string ObjectType, string LegacyKeyMasked, string Outcome, Guid? Id, string? RetentionEnd, string? Message);

internal sealed record ArchiveLoadView(int Loaded, int AlreadyArchived, int Conflicts, int Rejected, IReadOnlyList<ArchiveLoadOutcomeView> Items);

internal sealed record ArchiveVerifyBody(int? Limit);

internal sealed record ArchiveVerifyView(int Checked, int Verified, int Failed, int UnverifiedRemaining);
