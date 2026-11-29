using CoreIns.Modules.Work.Inbound;
using CoreIns.Modules.Work.Notes;
using CoreIns.Modules.Work.Requests;
using CoreIns.Modules.Work.Search;
using CoreIns.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoreIns.Modules.Work.Persistence;

/// <summary>
/// The Work module's EF Core context (schema <c>wrk</c>): activities (tasks with assignment and SLA clock) and the DSAR restriction table.
/// </summary>
internal sealed class WorkDbContext(DbContextOptions<WorkDbContext> options) : ModuleDbContext(options)
{
    public DbSet<ActivityRow> Activities => Set<ActivityRow>();

    public DbSet<AssigneeProfileRow> AssigneeProfiles => Set<AssigneeProfileRow>();

    public DbSet<AssignmentRuleRow> AssignmentRules => Set<AssignmentRuleRow>();

    public DbSet<QueueRow> Queues => Set<QueueRow>();

    public DbSet<PatternRow> Patterns => Set<PatternRow>();

    public DbSet<NoteRow> Notes => Set<NoteRow>();

    public DbSet<RecentItemRow> RecentItems => Set<RecentItemRow>();

    public DbSet<NoteVersionRow> NoteVersions => Set<NoteVersionRow>();

    public DbSet<InboundDocumentRow> InboundDocuments => Set<InboundDocumentRow>();

    public DbSet<RequestRow> Requests => Set<RequestRow>();

    public DbSet<RequestMessageRow> RequestMessages => Set<RequestMessageRow>();

    protected override string Schema => WorkModule.Schema;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.MapDsarRestrictions();

        modelBuilder.Entity<AssigneeProfileRow>(entity =>
        {
            entity.ToTable("assignee_profile");
            entity.HasKey(e => new { e.LegalEntityId, e.UserId }).HasName("pk_assignee_profile");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.UserId).HasColumnName("user_id").HasMaxLength(200);
            entity.Property(e => e.DisplayName).HasColumnName("display_name").HasMaxLength(200);
            entity.Property(e => e.Roles).HasColumnName("roles");
            entity.Property(e => e.Skills).HasColumnName("skills");
            entity.Property(e => e.Active).HasColumnName("active");
        });

        modelBuilder.Entity<QueueRow>(entity =>
        {
            entity.ToTable("queue");
            entity.HasKey(e => e.Code).HasName("pk_queue");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(100);
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(200);
            entity.Property(e => e.Roles).HasColumnName("roles");
        });

        modelBuilder.Entity<PatternRow>(entity =>
        {
            entity.ToTable("activity_pattern", table =>
            {
                table.HasCheckConstraint("ck_activity_pattern_priority", "priority IN ('NORMAL', 'HIGH')");
                table.HasCheckConstraint("ck_activity_pattern_minutes", "target_minutes > 0 AND escalation_minutes >= target_minutes");
            });
            entity.HasKey(e => e.Code).HasName("pk_activity_pattern");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(128);
            entity.Property(e => e.Version).HasColumnName("version").HasMaxLength(20);
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(300);
            entity.Property(e => e.Category).HasColumnName("category").HasMaxLength(64);
            entity.Property(e => e.Priority).HasColumnName("priority");
            entity.Property(e => e.QueueCode).HasColumnName("queue_code").HasMaxLength(100);
            entity.Property(e => e.SlaPolicy).HasColumnName("sla_policy").HasMaxLength(100);
            entity.Property(e => e.TargetMinutes).HasColumnName("target_minutes");
            entity.Property(e => e.EscalationMinutes).HasColumnName("escalation_minutes");
            entity.Property(e => e.GateBlocking).HasColumnName("gate_blocking");
            entity.Property(e => e.RaisingModules).HasColumnName("raising_modules");
            entity.Property(e => e.SuggestedAssignee).HasColumnName("suggested_assignee").HasMaxLength(200);
            entity.Property(e => e.AmountBandPercent).HasColumnName("amount_band_percent");
            entity.Property(e => e.Active).HasColumnName("active");
            entity.HasIndex(e => e.QueueCode).HasDatabaseName("ix_activity_pattern_queue");
        });

        modelBuilder.Entity<AssignmentRuleRow>(entity =>
        {
            entity.ToTable("assignment_rule", table => table.HasCheckConstraint("ck_assignment_rule_strategy", "strategy IN ('ROUND_ROBIN_OPEN_COUNT')"));
            entity.HasKey(e => e.RuleId).HasName("pk_assignment_rule");
            entity.Property(e => e.RuleId).HasColumnName("rule_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(100);
            entity.Property(e => e.QueueCode).HasColumnName("queue_code");
            entity.Property(e => e.PatternCode).HasColumnName("pattern_code");
            entity.Property(e => e.RequiredRole).HasColumnName("required_role");
            entity.Property(e => e.RequiredSkill).HasColumnName("required_skill");
            entity.Property(e => e.Strategy).HasColumnName("strategy");
            entity.Property(e => e.Priority).HasColumnName("priority");
            entity.Property(e => e.Active).HasColumnName("active");
            entity.HasIndex(e => new { e.LegalEntityId, e.Code }).IsUnique().HasDatabaseName("ux_assignment_rule_code");
            entity.HasIndex(e => new { e.LegalEntityId, e.QueueCode, e.Priority }).HasDatabaseName("ix_assignment_rule_queue");
        });

        modelBuilder.Entity<NoteRow>(entity =>
        {
            entity.ToTable("note", table =>
            {
                table.HasCheckConstraint("ck_note_visibility", "visibility IN ('STAFF', 'MANAGERS', 'PRIVATE')");
                table.HasCheckConstraint("ck_note_deleted", "(deleted_at IS NULL) = (deleted_by IS NULL)");
            });
            entity.HasKey(e => e.NoteId).HasName("pk_note");
            entity.Property(e => e.NoteId).HasColumnName("note_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ObjectModule).HasColumnName("object_module").HasMaxLength(8);
            entity.Property(e => e.ObjectType).HasColumnName("object_type").HasMaxLength(128);
            entity.Property(e => e.ObjectId).HasColumnName("object_id").HasMaxLength(200);
            entity.Property(e => e.Visibility).HasColumnName("visibility").HasMaxLength(16);
            entity.Property(e => e.Body).HasColumnName("body");
            entity.Property(e => e.SearchKey).HasColumnName("search_key");
            entity.Property(e => e.CurrentVersion).HasColumnName("current_version");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.DeletedBy).HasColumnName("deleted_by").HasMaxLength(200);
            entity.Property(e => e.DeletedAt).HasColumnName("deleted_at").HasColumnType("timestamptz");
            entity.Property(e => e.DeleteReason).HasColumnName("delete_reason");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => new { e.LegalEntityId, e.ObjectModule, e.ObjectType, e.ObjectId, e.CreatedAt }).HasDatabaseName("ix_note_object");
        });

        modelBuilder.Entity<RecentItemRow>(entity =>
        {
            entity.ToTable("recent_item");
            entity.HasKey(e => new { e.LegalEntityId, e.UserId, e.ObjectModule, e.ObjectType, e.ObjectId }).HasName("pk_recent_item");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.UserId).HasColumnName("user_id").HasMaxLength(200);
            entity.Property(e => e.ObjectModule).HasColumnName("object_module").HasMaxLength(8);
            entity.Property(e => e.ObjectType).HasColumnName("object_type").HasMaxLength(128);
            entity.Property(e => e.ObjectId).HasColumnName("object_id").HasMaxLength(200);
            entity.Property(e => e.Label).HasColumnName("label").HasMaxLength(80);
            entity.Property(e => e.ViewedAt).HasColumnName("viewed_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.UserId, e.ViewedAt }).HasDatabaseName("ix_recent_item_user");
        });

        modelBuilder.Entity<NoteVersionRow>(entity =>
        {
            entity.ToTable("note_version");
            entity.HasKey(e => new { e.NoteId, e.Version }).HasName("pk_note_version");
            entity.Property(e => e.NoteId).HasColumnName("note_id");
            entity.Property(e => e.Version).HasColumnName("version");
            entity.Property(e => e.Body).HasColumnName("body");
            entity.Property(e => e.Visibility).HasColumnName("visibility").HasMaxLength(16);
            entity.Property(e => e.EditedBy).HasColumnName("edited_by").HasMaxLength(200);
            entity.Property(e => e.EditedAt).HasColumnName("edited_at").HasColumnType("timestamptz");
            entity.HasOne<NoteRow>().WithMany().HasForeignKey(e => e.NoteId).HasConstraintName("fk_note_version_note");
        });

        modelBuilder.Entity<InboundDocumentRow>(entity =>
        {
            entity.ToTable("inbound_document", table =>
            {
                table.HasCheckConstraint("ck_inbound_state", "state IN ('QUARANTINED', 'CLEAN', 'INFECTED', 'VERIFIED', 'REJECTED', 'SPLIT')");
                // An infected or unscanned file can never be CLEAN, verified or split (BO-WRK-11).
                table.HasCheckConstraint("ck_inbound_clean_scanned", "state NOT IN ('CLEAN', 'VERIFIED', 'SPLIT') OR scan_verdict = 'CLEAN'");
                table.HasCheckConstraint("ck_inbound_infected", "scan_verdict IS DISTINCT FROM 'INFECTED' OR (state IN ('INFECTED', 'REJECTED') AND archive_id IS NULL)");
                table.HasCheckConstraint("ck_inbound_hold", "redacted_archive_id IS NULL OR (legal_hold AND archive_id IS NOT NULL)");
            });
            entity.HasKey(e => e.InboundDocumentId).HasName("pk_inbound_document");
            entity.Property(e => e.InboundDocumentId).HasColumnName("inbound_document_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.EnvelopeId).HasColumnName("envelope_id");
            entity.Property(e => e.InboundNumber).HasColumnName("inbound_number").HasMaxLength(40);
            entity.Property(e => e.FileName).HasColumnName("file_name").HasMaxLength(200);
            entity.Property(e => e.ContentType).HasColumnName("content_type").HasMaxLength(100);
            entity.Property(e => e.SizeBytes).HasColumnName("size_bytes");
            entity.Property(e => e.ContentHash).HasColumnName("content_hash").HasMaxLength(64);
            entity.Property(e => e.ArchiveId).HasColumnName("archive_id");
            entity.Property(e => e.Channel).HasColumnName("channel").HasMaxLength(32);
            entity.Property(e => e.Sender).HasColumnName("sender");
            entity.Property(e => e.EnvelopeMetadata).HasColumnName("envelope_metadata");
            entity.Property(e => e.SuggestedClass).HasColumnName("suggested_class").HasMaxLength(64);
            entity.Property(e => e.DocumentClass).HasColumnName("document_class").HasMaxLength(64);
            entity.Property(e => e.LinkObject).HasColumnName("link_object").HasMaxLength(340);
            entity.Property(e => e.KeyedData).HasColumnName("keyed_data");
            entity.Property(e => e.State).HasColumnName("state").HasMaxLength(16);
            entity.Property(e => e.ScanVerdict).HasColumnName("scan_verdict").HasMaxLength(16);
            entity.Property(e => e.ScanSignature).HasColumnName("scan_signature").HasMaxLength(200);
            entity.Property(e => e.Scanner).HasColumnName("scanner").HasMaxLength(32);
            entity.Property(e => e.ScannedAt).HasColumnName("scanned_at").HasColumnType("timestamptz");
            entity.Property(e => e.ParentId).HasColumnName("parent_id");
            entity.Property(e => e.PageRange).HasColumnName("page_range").HasMaxLength(64);
            entity.Property(e => e.RejectReason).HasColumnName("reject_reason");
            entity.Property(e => e.RedactedArchiveId).HasColumnName("redacted_archive_id");
            entity.Property(e => e.RedactionReason).HasColumnName("redaction_reason");
            entity.Property(e => e.LegalHold).HasColumnName("legal_hold");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.VerifiedBy).HasColumnName("verified_by").HasMaxLength(200);
            entity.Property(e => e.VerifiedAt).HasColumnName("verified_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => e.InboundNumber).IsUnique().HasDatabaseName("ux_inbound_document_number");
            entity.HasIndex(e => new { e.LegalEntityId, e.State, e.CreatedAt }).HasDatabaseName("ix_inbound_document_queue");
            entity.HasIndex(e => new { e.LegalEntityId, e.LinkObject }).HasDatabaseName("ix_inbound_document_link");
            entity.HasIndex(e => e.EnvelopeId).HasDatabaseName("ix_inbound_document_envelope");
        });

        modelBuilder.Entity<RequestRow>(entity =>
        {
            entity.ToTable("request", table =>
            {
                table.HasCheckConstraint("ck_request_status", "status IN ('OPEN', 'INFO_REQUESTED', 'ANSWERED', 'WITHDRAWN', 'CLOSED', 'CONVERTED')");
                table.HasCheckConstraint("ck_request_final_status", "final_status IS NULL OR final_status IN ('CLOSED', 'WITHDRAWN', 'REJECTED')");
                table.HasCheckConstraint("ck_request_final", "(status IN ('WITHDRAWN', 'CLOSED', 'CONVERTED')) = (closed_at IS NOT NULL)");
            });
            entity.HasKey(e => e.RequestId).HasName("pk_request");
            entity.Property(e => e.RequestId).HasColumnName("request_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Number).HasColumnName("number").HasMaxLength(40);
            entity.Property(e => e.RequestType).HasColumnName("request_type").HasMaxLength(64);
            entity.Property(e => e.RequesterRealm).HasColumnName("requester_realm").HasMaxLength(32);
            entity.Property(e => e.RequesterRef).HasColumnName("requester_ref").HasMaxLength(200);
            entity.Property(e => e.Channel).HasColumnName("channel").HasMaxLength(32);
            entity.Property(e => e.ObjectModule).HasColumnName("object_module").HasMaxLength(8);
            entity.Property(e => e.ObjectType).HasColumnName("object_type").HasMaxLength(128);
            entity.Property(e => e.ObjectId).HasColumnName("object_id").HasMaxLength(200);
            entity.Property(e => e.Subject).HasColumnName("subject").HasMaxLength(200);
            entity.Property(e => e.Body).HasColumnName("body");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
            entity.Property(e => e.ActivityId).HasColumnName("activity_id");
            entity.Property(e => e.ActivityNumber).HasColumnName("activity_number").HasMaxLength(64);
            entity.Property(e => e.QueueCode).HasColumnName("queue_code").HasMaxLength(100);
            entity.Property(e => e.SlaPolicy).HasColumnName("sla_policy").HasMaxLength(100);
            entity.Property(e => e.TargetAt).HasColumnName("target_at").HasColumnType("timestamptz");
            entity.Property(e => e.AnsweredAt).HasColumnName("answered_at").HasColumnType("timestamptz");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at").HasColumnType("timestamptz");
            entity.Property(e => e.FinalStatus).HasColumnName("final_status").HasMaxLength(16);
            entity.Property(e => e.CloseReason).HasColumnName("close_reason");
            entity.Property(e => e.ComplaintId).HasColumnName("complaint_id");
            entity.Property(e => e.ComplaintNumber).HasColumnName("complaint_number").HasMaxLength(64);
            entity.Property(e => e.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => e.Number).IsUnique().HasDatabaseName("ux_request_number");
            entity.HasIndex(e => new { e.LegalEntityId, e.Status, e.CreatedAt }).HasDatabaseName("ix_request_status");
            entity.HasIndex(e => new { e.LegalEntityId, e.ObjectModule, e.ObjectType, e.ObjectId }).HasDatabaseName("ix_request_object");
            entity.HasIndex(e => e.ActivityId).HasDatabaseName("ix_request_activity");
        });

        modelBuilder.Entity<RequestMessageRow>(entity =>
        {
            entity.ToTable("request_message", table => table.HasCheckConstraint("ck_request_message_kind", "kind IN ('SUBMITTED', 'REPLY', 'INFO_REQUEST', 'INFO_PROVIDED')"));
            entity.HasKey(e => e.MessageId).HasName("pk_request_message");
            entity.Property(e => e.MessageId).HasColumnName("message_id");
            entity.Property(e => e.RequestId).HasColumnName("request_id");
            entity.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(16);
            entity.Property(e => e.Body).HasColumnName("body");
            entity.Property(e => e.Author).HasColumnName("author").HasMaxLength(200);
            entity.Property(e => e.At).HasColumnName("at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.RequestId, e.At }).HasDatabaseName("ix_request_message_request");
            entity.HasOne<RequestRow>().WithMany().HasForeignKey(e => e.RequestId).HasConstraintName("fk_request_message_request");
        });

        modelBuilder.Entity<ActivityRow>(entity =>
        {
            entity.ToTable("activity", table =>
            {
                table.HasCheckConstraint("ck_activity_state", "state IN ('OPEN', 'COMPLETED', 'SKIPPED', 'CANCELLED')");
                table.HasCheckConstraint("ck_activity_assignee_type", "assignee_type IN ('USER', 'GROUP', 'QUEUE')");
                table.HasCheckConstraint("ck_activity_closed", "(state = 'OPEN') = (closed_at IS NULL)");
            });
            entity.HasKey(e => e.ActivityId).HasName("pk_activity");
            entity.Property(e => e.ActivityId).HasColumnName("activity_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Number).HasColumnName("number").HasMaxLength(64);
            entity.Property(e => e.PatternCode).HasColumnName("pattern_code");
            entity.Property(e => e.PatternVersion).HasColumnName("pattern_version");
            entity.Property(e => e.Title).HasColumnName("title");
            entity.Property(e => e.Category).HasColumnName("category");
            entity.Property(e => e.Priority).HasColumnName("priority");
            entity.Property(e => e.SlaPolicy).HasColumnName("sla_policy");
            entity.Property(e => e.GateBlocking).HasColumnName("gate_blocking");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.PrimaryModule).HasColumnName("primary_module");
            entity.Property(e => e.PrimaryType).HasColumnName("primary_type");
            entity.Property(e => e.PrimaryId).HasColumnName("primary_id");
            entity.Property(e => e.SecondaryRefs).HasColumnName("secondary_refs").HasColumnType("jsonb");
            entity.Property(e => e.SubjectPartyId).HasColumnName("subject_party_id");
            entity.Property(e => e.RaisingModule).HasColumnName("raising_module");
            entity.Property(e => e.CauseRef).HasColumnName("cause_ref");
            entity.Property(e => e.AssigneeType).HasColumnName("assignee_type");
            entity.Property(e => e.AssigneeId).HasColumnName("assignee_id");
            entity.Property(e => e.QueueCode).HasColumnName("queue_code");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.TargetAt).HasColumnName("target_at").HasColumnType("timestamptz");
            entity.Property(e => e.AmountBand).HasColumnName("amount_band").HasMaxLength(32);
            entity.Property(e => e.EscalationAt).HasColumnName("escalation_at").HasColumnType("timestamptz");
            entity.Property(e => e.BreachedAt).HasColumnName("breached_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at").HasColumnType("timestamptz");
            entity.Property(e => e.ClosedBy).HasColumnName("closed_by");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.Note).HasColumnName("note");
            entity.Property(e => e.CloseReason).HasColumnName("close_reason");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => e.Number).IsUnique().HasDatabaseName("ux_activity_number");
            // One open activity per pattern, primary object and cause (WRK-ERR-DUPLICATE); closing frees the key.
            entity.HasIndex(e => new { e.LegalEntityId, e.PatternCode, e.PrimaryModule, e.PrimaryType, e.PrimaryId, e.CauseRef })
                .IsUnique().HasFilter("state = 'OPEN'").HasDatabaseName("ux_activity_open_duplicate");
            entity.HasIndex(e => new { e.LegalEntityId, e.State, e.AssigneeType, e.AssigneeId, e.TargetAt }).HasDatabaseName("ix_activity_inbox");
            entity.HasIndex(e => new { e.LegalEntityId, e.PrimaryModule, e.PrimaryType, e.PrimaryId }).HasDatabaseName("ix_activity_primary_object");
            entity.HasIndex(e => e.SubjectPartyId).HasDatabaseName("ix_activity_subject_party");
            entity.HasIndex(e => e.TargetAt).HasFilter("state = 'OPEN' AND breached_at IS NULL").HasDatabaseName("ix_activity_sla_sweep");
        });
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations</c>.</summary>
internal sealed class WorkDbContextDesignTimeFactory : IDesignTimeDbContextFactory<WorkDbContext>
{
    public WorkDbContext CreateDbContext(string[] args) =>
        new(ModuleDbContextRegistration.MigrationOptions<WorkDbContext>("Host=localhost;Database=coreins_design;Username=design", WorkModule.Schema));
}
