using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoreIns.Modules.Documents.Persistence;

/// <summary>The Documents module's EF Core context (schema <c>doc</c>): documents, deliveries, delivery evidence and archived content.</summary>
internal sealed class DocumentsDbContext(DbContextOptions<DocumentsDbContext> options) : ModuleDbContext(options)
{
    public DbSet<DocumentRow> Documents => Set<DocumentRow>();

    public DbSet<DeliveryRow> Deliveries => Set<DeliveryRow>();

    public DbSet<EvidenceRow> Evidence => Set<EvidenceRow>();

    public DbSet<ArchiveRow> Archives => Set<ArchiveRow>();

    public DbSet<DocumentTypeRow> DocumentTypes => Set<DocumentTypeRow>();

    public DbSet<TemplateRow> Templates => Set<TemplateRow>();

    public DbSet<ClauseRow> Clauses => Set<ClauseRow>();

    public DbSet<BatchRow> Batches => Set<BatchRow>();

    public DbSet<SignatureEnvelopeRow> SignatureEnvelopes => Set<SignatureEnvelopeRow>();

    public DbSet<SignerRow> Signers => Set<SignerRow>();

    public DbSet<SignatureEventRow> SignatureEvents => Set<SignatureEventRow>();

    protected override string Schema => DocumentsModule.Schema;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.MapDsarRestrictions();

        modelBuilder.Entity<DocumentRow>(entity =>
        {
            entity.ToTable("document", t => t.HasCheckConstraint("ck_document_status", "status IN ('Requested','Rendering','Rendered','Failed','Superseded')"));
            entity.HasKey(e => e.DocumentId).HasName("pk_document");
            entity.Property(e => e.DocumentId).HasColumnName("document_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.DocumentNumber).HasColumnName("document_number");
            entity.Property(e => e.TemplateKey).HasColumnName("template_key");
            entity.Property(e => e.TemplateVersion).HasColumnName("template_version");
            entity.Property(e => e.RequestNo).HasColumnName("request_no");
            entity.Property(e => e.SubjectModule).HasColumnName("subject_module");
            entity.Property(e => e.SubjectType).HasColumnName("subject_type");
            entity.Property(e => e.SubjectId).HasColumnName("subject_id");
            entity.Property(e => e.RecipientPartyId).HasColumnName("recipient_party_id");
            entity.HasIndex(e => e.RecipientPartyId).HasDatabaseName("ix_document_recipient_party");
            entity.Property(e => e.Language).HasColumnName("language").HasColumnType("char(2)");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Medium).HasColumnName("medium");
            entity.Property(e => e.ArchiveId).HasColumnName("archive_id");
            entity.HasIndex(e => e.ArchiveId).HasDatabaseName("ix_document_archive");
            entity.Property(e => e.ContentHash).HasColumnName("content_hash").HasColumnType("char(64)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.RenderedAt).HasColumnName("rendered_at").HasColumnType("timestamptz");
            entity.Property(e => e.Hidden).HasColumnName("hidden").HasDefaultValue(false);
            entity.Property(e => e.HiddenReason).HasColumnName("hidden_reason");
            entity.Property(e => e.SupersededBy).HasColumnName("superseded_by");
            entity.Property(e => e.WithdrawnReason).HasColumnName("withdrawn_reason");

            // De-duplication of a request (REQ-DOC RT-11): one document per template and request number.
            entity.HasIndex(e => new { e.LegalEntityId, e.TemplateKey, e.RequestNo }).IsUnique().HasDatabaseName("ux_document_request");
            entity.HasIndex(e => new { e.LegalEntityId, e.DocumentNumber }).IsUnique().HasDatabaseName("ux_document_number");
            entity.HasIndex(e => new { e.SubjectModule, e.SubjectType, e.SubjectId }).HasDatabaseName("ix_document_subject");

            // Library search (BO-DOC-01): newest first within the legal entity, optionally narrowed by type or status.
            entity.HasIndex(e => new { e.LegalEntityId, e.CreatedAt, e.DocumentNumber }).IsDescending(false, true, true).HasDatabaseName("ix_document_library");
            entity.HasIndex(e => new { e.LegalEntityId, e.TemplateKey, e.CreatedAt }).HasDatabaseName("ix_document_library_type");
            entity.HasIndex(e => new { e.LegalEntityId, e.Status, e.CreatedAt }).HasDatabaseName("ix_document_library_status");
        });

        modelBuilder.Entity<DeliveryRow>(entity =>
        {
            entity.ToTable("delivery", t =>
            {
                t.HasCheckConstraint("ck_delivery_status", "status IN ('Pending','Sent','Delivered','Failed','Bounced')");
                t.HasCheckConstraint("ck_delivery_delivered_date", "status <> 'Delivered' OR notification_date IS NOT NULL");
            });
            entity.HasKey(e => e.DeliveryId).HasName("pk_delivery");
            entity.Property(e => e.DeliveryId).HasColumnName("delivery_id");
            entity.Property(e => e.DocumentId).HasColumnName("document_id");
            entity.Property(e => e.RecipientPartyId).HasColumnName("recipient_party_id");
            entity.HasIndex(e => e.RecipientPartyId).HasDatabaseName("ix_delivery_recipient_party");
            entity.Property(e => e.RecipientRole).HasColumnName("recipient_role");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.Medium).HasColumnName("medium");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.ProofLevel).HasColumnName("proof_level");
            entity.Property(e => e.NotificationDate).HasColumnName("notification_date");
            entity.Property(e => e.FailureReason).HasColumnName("failure_reason");
            entity.Property(e => e.IsReprint).HasColumnName("is_reprint");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => e.DocumentId).HasDatabaseName("ix_delivery_document");
        });

        modelBuilder.Entity<EvidenceRow>(entity =>
        {
            entity.ToTable("evidence");
            entity.HasKey(e => e.EvidenceId).HasName("pk_evidence");
            entity.Property(e => e.EvidenceId).HasColumnName("evidence_id");
            entity.Property(e => e.DeliveryId).HasColumnName("delivery_id");
            entity.HasIndex(e => e.DeliveryId).HasDatabaseName("ix_evidence_delivery");
            entity.Property(e => e.DocumentId).HasColumnName("document_id");
            entity.Property(e => e.Provider).HasColumnName("provider");
            entity.Property(e => e.ProviderEventId).HasColumnName("provider_event_id");
            entity.Property(e => e.EventType).HasColumnName("event_type");
            entity.Property(e => e.ProofDate).HasColumnName("proof_date");
            entity.Property(e => e.ProofReference).HasColumnName("proof_reference");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.ReceivedAt).HasColumnName("received_at").HasColumnType("timestamptz");
            // The provider event id is the idempotency key of a callback.
            entity.HasIndex(e => new { e.Provider, e.ProviderEventId }).IsUnique().HasDatabaseName("ux_evidence_provider_event");
            entity.HasIndex(e => e.DocumentId).HasDatabaseName("ix_evidence_document");
        });

        modelBuilder.Entity<DocumentTypeRow>(entity =>
        {
            entity.ToTable("document_type");
            entity.HasKey(e => e.DocumentType).HasName("pk_document_type");
            entity.Property(e => e.DocumentType).HasColumnName("document_type");
            entity.Property(e => e.DefaultMedium).HasColumnName("default_medium");
            entity.Property(e => e.TitleEl).HasColumnName("title_el");
            entity.Property(e => e.TitleEn).HasColumnName("title_en");
            entity.Property(e => e.RequiredFields).HasColumnName("required_fields").HasColumnType("text[]");
            entity.Property(e => e.CustomerVisible).HasColumnName("customer_visible").HasDefaultValue(false);
        });

        // Versioned letter templates (BO-DOC-05). A NULL scope column is a wildcard; only APPROVED versions are ever resolved.
        modelBuilder.Entity<TemplateRow>(entity =>
        {
            entity.ToTable("template", t =>
            {
                t.HasCheckConstraint("ck_template_status", "status IN ('DRAFT','APPROVED')");
                t.HasCheckConstraint("ck_template_valid", "valid_to IS NULL OR valid_to >= valid_from");
            });
            entity.HasKey(e => e.TemplateId).HasName("pk_template");
            entity.Property(e => e.TemplateId).HasColumnName("template_id");
            entity.Property(e => e.DocumentType).HasColumnName("document_type");
            entity.Property(e => e.Version).HasColumnName("version");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.ValidFrom).HasColumnName("valid_from");
            entity.Property(e => e.ValidTo).HasColumnName("valid_to");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.LineOfBusiness).HasColumnName("line_of_business");
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction");
            entity.Property(e => e.TitleEl).HasColumnName("title_el");
            entity.Property(e => e.BodyEl).HasColumnName("body_el");
            entity.Property(e => e.TitleEn).HasColumnName("title_en");
            entity.Property(e => e.BodyEn).HasColumnName("body_en");
            entity.Property(e => e.ApprovedAt).HasColumnName("approved_at").HasColumnType("timestamptz");
            entity.Property(e => e.ApprovedBy).HasColumnName("approved_by");
            entity.HasIndex(e => new { e.DocumentType, e.Version }).IsUnique().HasDatabaseName("ux_template_version");
        });

        modelBuilder.Entity<ClauseRow>(entity =>
        {
            entity.ToTable("clause", t => t.HasCheckConstraint("ck_clause_status", "status IN ('DRAFT','APPROVED')"));
            entity.HasKey(e => e.ClauseId).HasName("pk_clause");
            entity.Property(e => e.ClauseId).HasColumnName("clause_id");
            entity.Property(e => e.Code).HasColumnName("code");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.TitleEl).HasColumnName("title_el");
            entity.Property(e => e.TextEl).HasColumnName("text_el");
            entity.Property(e => e.TitleEn).HasColumnName("title_en");
            entity.Property(e => e.TextEn).HasColumnName("text_en");
            entity.HasIndex(e => e.Code).IsUnique().HasDatabaseName("ux_clause_code");
        });

        // Document request batches (BO-DOC-09): one row per batch key; the stored outcomes make a replay return the same answer.
        modelBuilder.Entity<BatchRow>(entity =>
        {
            entity.ToTable("batch");
            entity.HasKey(e => e.BatchId).HasName("pk_batch");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.BatchKey).HasColumnName("batch_key");
            entity.Property(e => e.RequestHash).HasColumnName("request_hash").HasColumnType("char(64)");
            entity.Property(e => e.ItemCount).HasColumnName("item_count");
            entity.Property(e => e.Outcomes).HasColumnName("outcomes").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.HasIndex(e => new { e.LegalEntityId, e.BatchKey }).IsUnique().HasDatabaseName("ux_batch_key");
        });

        // E-signature envelopes (BO-DOC-10): the envelope, its signatories and the provider events already applied.
        modelBuilder.Entity<SignatureEnvelopeRow>(entity =>
        {
            entity.ToTable("signature_envelope", t => t.HasCheckConstraint("ck_signature_envelope_status", "status IN ('Draft','Sent','Completed','Declined','Expired','Voided')"));
            entity.HasKey(e => e.EnvelopeId).HasName("pk_signature_envelope");
            entity.Property(e => e.EnvelopeId).HasColumnName("envelope_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.SubjectModule).HasColumnName("subject_module");
            entity.Property(e => e.SubjectType).HasColumnName("subject_type");
            entity.Property(e => e.SubjectId).HasColumnName("subject_id");
            entity.Property(e => e.Level).HasColumnName("level");
            entity.Property(e => e.Provider).HasColumnName("provider");
            entity.Property(e => e.ProviderRef).HasColumnName("provider_ref");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Deadline).HasColumnName("deadline").HasColumnType("timestamptz");
            entity.Property(e => e.Documents).HasColumnName("documents").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.SentAt).HasColumnName("sent_at").HasColumnType("timestamptz");
            entity.Property(e => e.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamptz");
            entity.Property(e => e.VoidedAt).HasColumnName("voided_at").HasColumnType("timestamptz");
            entity.Property(e => e.VoidReason).HasColumnName("void_reason");
            entity.Property(e => e.RowVersion).HasColumnName("row_version").IsConcurrencyToken();
            entity.HasIndex(e => new { e.LegalEntityId, e.CreatedAt }).HasDatabaseName("ix_signature_envelope_created");
            entity.HasIndex(e => new { e.SubjectModule, e.SubjectType, e.SubjectId }).HasDatabaseName("ix_signature_envelope_subject");
        });

        modelBuilder.Entity<SignerRow>(entity =>
        {
            entity.ToTable("signer", t => t.HasCheckConstraint("ck_signer_status", "status IN ('Pending','Notified','Viewed','Signed','Declined')"));
            entity.HasKey(e => e.SignerId).HasName("pk_signer");
            entity.Property(e => e.SignerId).HasColumnName("signer_id");
            entity.Property(e => e.EnvelopeId).HasColumnName("envelope_id");
            entity.Property(e => e.Role).HasColumnName("role");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.MaskedIdentifier).HasColumnName("masked_identifier");
            entity.Property(e => e.IdentifierHash).HasColumnName("identifier_hash").HasColumnType("char(64)");
            entity.Property(e => e.Order).HasColumnName("sign_order");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.ReminderCount).HasColumnName("reminder_count");
            entity.Property(e => e.LastRemindedAt).HasColumnName("last_reminded_at").HasColumnType("timestamptz");
            entity.Property(e => e.SignedAt).HasColumnName("signed_at").HasColumnType("timestamptz");
            entity.HasOne<SignatureEnvelopeRow>().WithMany().HasForeignKey(e => e.EnvelopeId).HasConstraintName("fk_signer_envelope");
            entity.HasIndex(e => e.EnvelopeId).HasDatabaseName("ix_signer_envelope");
            entity.HasIndex(e => e.PartyId).HasDatabaseName("ix_signer_party");
        });

        modelBuilder.Entity<SignatureEventRow>(entity =>
        {
            entity.ToTable("signature_event");
            entity.HasKey(e => e.SignatureEventId).HasName("pk_signature_event");
            entity.Property(e => e.SignatureEventId).HasColumnName("signature_event_id");
            entity.Property(e => e.EnvelopeId).HasColumnName("envelope_id");
            entity.Property(e => e.SignerId).HasColumnName("signer_id");
            entity.Property(e => e.Provider).HasColumnName("provider");
            entity.Property(e => e.ProviderEventId).HasColumnName("provider_event_id");
            entity.Property(e => e.EventType).HasColumnName("event_type");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.ReceivedAt).HasColumnName("received_at").HasColumnType("timestamptz");
            entity.HasOne<SignatureEnvelopeRow>().WithMany().HasForeignKey(e => e.EnvelopeId).HasConstraintName("fk_signature_event_envelope");
            entity.HasIndex(e => new { e.Provider, e.ProviderEventId }).IsUnique().HasDatabaseName("ux_signature_event_provider");
            entity.HasIndex(e => e.EnvelopeId).HasDatabaseName("ix_signature_event_envelope");
        });

        modelBuilder.Entity<ArchiveRow>(entity =>
        {
            entity.ToTable("archive", t => t.HasCheckConstraint("ck_archive_hash", "content_hash ~ '^[0-9a-f]{64}$'"));
            entity.HasKey(e => e.ArchiveId).HasName("pk_archive");
            entity.Property(e => e.ArchiveId).HasColumnName("archive_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ContentType).HasColumnName("content_type");
            entity.Property(e => e.Content).HasColumnName("content").HasColumnType("bytea");
            entity.Property(e => e.ContentHash).HasColumnName("content_hash").HasColumnType("char(64)");
            entity.Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.ParentArchiveId).HasColumnName("parent_archive_id");
            entity.Property(e => e.RenditionKind).HasColumnName("rendition_kind");
            entity.Property(e => e.RetentionClass).HasColumnName("retention_class");
            entity.HasIndex(e => e.ParentArchiveId).HasDatabaseName("ix_archive_parent");
            entity.HasIndex(e => new { e.LegalEntityId, e.CreatedAt }).HasDatabaseName("ix_archive_created");
        });
    }
}

internal sealed class DocumentRow
{
    public DocumentId DocumentId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string DocumentNumber { get; set; } = string.Empty;

    public string TemplateKey { get; set; } = string.Empty;

    /// <summary>The template version the document was rendered from (BO-DOC-05); null for documents before the catalogue.</summary>
    public int? TemplateVersion { get; set; }

    public string RequestNo { get; set; } = string.Empty;

    public string SubjectModule { get; set; } = string.Empty;

    public string SubjectType { get; set; } = string.Empty;

    public string SubjectId { get; set; } = string.Empty;

    public PartyId RecipientPartyId { get; set; }

    public string Language { get; set; } = "el";

    public string Status { get; set; } = string.Empty;

    public string Medium { get; set; } = string.Empty;

    public Guid ArchiveId { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant? RenderedAt { get; set; }

    /// <summary>Hidden from the default library lists (BO-DOC-02); the document, its archive and deliveries are untouched.</summary>
    public bool Hidden { get; set; }

    public string? HiddenReason { get; set; }

    /// <summary>The document that replaced this one (set with status Superseded); null when withdrawn or not superseded.</summary>
    public DocumentId? SupersededBy { get; set; }

    /// <summary>Why the document was withdrawn or replaced; set together with status Superseded.</summary>
    public string? WithdrawnReason { get; set; }
}

internal sealed class DeliveryRow
{
    public DeliveryId DeliveryId { get; set; }

    public DocumentId DocumentId { get; set; }

    public PartyId RecipientPartyId { get; set; }

    public string RecipientRole { get; set; } = "ADDRESSEE";

    public string Channel { get; set; } = string.Empty;

    public string Medium { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string? ProofLevel { get; set; }

    /// <summary>The date delivery was proven. Null until a provider proof exists: no proof, no notification date.</summary>
    public BusinessDate? NotificationDate { get; set; }

    public string? FailureReason { get; set; }

    public bool IsReprint { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }
}

internal sealed class EvidenceRow
{
    public Guid EvidenceId { get; set; }

    public DeliveryId DeliveryId { get; set; }

    public DocumentId DocumentId { get; set; }

    public string Provider { get; set; } = string.Empty;

    public string ProviderEventId { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public BusinessDate? ProofDate { get; set; }

    public string? ProofReference { get; set; }

    /// <summary>What DOC did with the callback: APPLIED, IGNORED_TERMINAL, IGNORED_TERMINAL_CONFLICT or REJECTED_NO_PROOF.</summary>
    public string Outcome { get; set; } = string.Empty;

    public Instant ReceivedAt { get; set; }
}

internal sealed class ArchiveRow
{
    public Guid ArchiveId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string ContentType { get; set; } = string.Empty;

    public byte[] Content { get; set; } = [];

    public string ContentHash { get; set; } = string.Empty;

    public string Metadata { get; set; } = "{}";

    public Instant CreatedAt { get; set; }

    /// <summary>For a rendition (e.g. the PDF next to the HTML letter): the archive entry it belongs to (BO-DOC-04).</summary>
    public Guid? ParentArchiveId { get; set; }

    public string? RenditionKind { get; set; }

    /// <summary>Retention class from the market pack list; null until set (durations are not invented, D-REG-07).</summary>
    public string? RetentionClass { get; set; }
}

internal sealed class SignatureEnvelopeRow
{
    public Guid EnvelopeId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string SubjectModule { get; set; } = string.Empty;

    public string SubjectType { get; set; } = string.Empty;

    public string SubjectId { get; set; } = string.Empty;

    /// <summary>SIMPLE, ADVANCED or QUALIFIED; the stub provider supports SIMPLE only.</summary>
    public string Level { get; set; } = "SIMPLE";

    public string Provider { get; set; } = string.Empty;

    public string? ProviderRef { get; set; }

    /// <summary>Draft, Sent, Completed, Declined, Expired or Voided.</summary>
    public string Status { get; set; } = "Draft";

    public Instant? Deadline { get; set; }

    /// <summary>The documents (id, content hash, signed archive id once completed) as JSON, in request order.</summary>
    public string Documents { get; set; } = "[]";

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant? SentAt { get; set; }

    public Instant? CompletedAt { get; set; }

    public Instant? VoidedAt { get; set; }

    public string? VoidReason { get; set; }

    /// <summary>Optimistic concurrency token: every change increments it, so two racing commands cannot both win.</summary>
    public int RowVersion { get; set; }
}

internal sealed class SignerRow
{
    public Guid SignerId { get; set; }

    public Guid EnvelopeId { get; set; }

    public string Role { get; set; } = string.Empty;

    public PartyId PartyId { get; set; }

    /// <summary>The identifier (email) with most characters hidden; the clear value is not stored.</summary>
    public string MaskedIdentifier { get; set; } = string.Empty;

    /// <summary>SHA-256 of the lower-cased identifier (blind index; no clear value is kept while only the stub provider exists).</summary>
    public string IdentifierHash { get; set; } = string.Empty;

    public int Order { get; set; }

    /// <summary>Pending, Notified, Viewed, Signed or Declined.</summary>
    public string Status { get; set; } = "Pending";

    public int ReminderCount { get; set; }

    public Instant? LastRemindedAt { get; set; }

    public Instant? SignedAt { get; set; }
}

/// <summary>A provider event already applied to an envelope; the unique (provider, event id) key makes a replay a no-op.</summary>
internal sealed class SignatureEventRow
{
    public Guid SignatureEventId { get; set; }

    public Guid EnvelopeId { get; set; }

    public Guid? SignerId { get; set; }

    public string Provider { get; set; } = string.Empty;

    public string ProviderEventId { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public string Outcome { get; set; } = string.Empty;

    public Instant ReceivedAt { get; set; }
}

internal sealed class BatchRow
{
    public Guid BatchId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string BatchKey { get; set; } = string.Empty;

    /// <summary>SHA-256 of the batch content, so a repeated key with other content is refused.</summary>
    public string RequestHash { get; set; } = string.Empty;

    public int ItemCount { get; set; }

    /// <summary>Per-item outcomes as JSON, in request order.</summary>
    public string Outcomes { get; set; } = "[]";

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}

internal sealed class DocumentTypeRow
{
    public string DocumentType { get; set; } = string.Empty;

    public string DefaultMedium { get; set; } = string.Empty;

    public string TitleEl { get; set; } = string.Empty;

    public string TitleEn { get; set; } = string.Empty;

    public string[] RequiredFields { get; set; } = [];

    /// <summary>Letters of this type may be shown to the customer (portal). False for internal types; a new type is internal until set.</summary>
    public bool CustomerVisible { get; set; }
}

internal sealed class TemplateRow
{
    public Guid TemplateId { get; set; }

    public string DocumentType { get; set; } = string.Empty;

    public int Version { get; set; }

    /// <summary>DRAFT or APPROVED.</summary>
    public string Status { get; set; } = "DRAFT";

    public DateOnly ValidFrom { get; set; }

    public DateOnly? ValidTo { get; set; }

    public string? ProductCode { get; set; }

    public string? LineOfBusiness { get; set; }

    public string? Jurisdiction { get; set; }

    public string TitleEl { get; set; } = string.Empty;

    public string BodyEl { get; set; } = string.Empty;

    public string TitleEn { get; set; } = string.Empty;

    public string BodyEn { get; set; } = string.Empty;

    public Instant? ApprovedAt { get; set; }

    public string? ApprovedBy { get; set; }
}

internal sealed class ClauseRow
{
    public Guid ClauseId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Status { get; set; } = "DRAFT";

    public string TitleEl { get; set; } = string.Empty;

    public string TextEl { get; set; } = string.Empty;

    public string TitleEn { get; set; } = string.Empty;

    public string TextEn { get; set; } = string.Empty;
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> on this project.</summary>
internal sealed class DocumentsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<DocumentsDbContext>
{
    public DocumentsDbContext CreateDbContext(string[] args) =>
        new(ModuleDbContextRegistration.MigrationOptions<DocumentsDbContext>("Host=localhost;Database=coreins_design;Username=design", DocumentsModule.Schema));
}
