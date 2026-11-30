using CoreIns.Modules.Claims.Domain;
using CoreIns.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoreIns.Modules.Claims.Persistence;

/// <summary>
/// The Claims module's EF Core context (schema <c>clm</c>), sharing the scope's <see cref="DbSession"/> connection and
/// transaction so claim rows, outbox events and audit records commit together. Immutability triggers (FNOL snapshot,
/// claim identity columns) are created by the migration in SQL.
/// </summary>
internal sealed class ClaimsDbContext(DbContextOptions<ClaimsDbContext> options) : ModuleDbContext(options)
{
    public DbSet<ClaimRow> Claims => Set<ClaimRow>();

    public DbSet<FnolSnapshotRow> FnolSnapshots => Set<FnolSnapshotRow>();

    public DbSet<FnolDraftRow> FnolDrafts => Set<FnolDraftRow>();

    public DbSet<CatEventRow> CatEvents => Set<CatEventRow>();

    public DbSet<CertificateRequestRow> CertificateRequests => Set<CertificateRequestRow>();

    public DbSet<StatutoryOfferRow> StatutoryOffers => Set<StatutoryOfferRow>();

    public DbSet<ServiceRequestRow> ServiceRequests => Set<ServiceRequestRow>();

    public DbSet<VendorRefRow> VendorRefs => Set<VendorRefRow>();

    public DbSet<VendorInvoiceRow> VendorInvoices => Set<VendorInvoiceRow>();

    public DbSet<ConversationRow> Conversations => Set<ConversationRow>();

    public DbSet<DiaryEntryRow> DiaryEntries => Set<DiaryEntryRow>();

    public DbSet<FraudScoreRow> FraudScores => Set<FraudScoreRow>();

    public DbSet<ClaimantRow> Claimants => Set<ClaimantRow>();

    public DbSet<IncidentRow> Incidents => Set<IncidentRow>();

    public DbSet<ExposureRow> Exposures => Set<ExposureRow>();

    public DbSet<ReserveLineRow> ReserveLines => Set<ReserveLineRow>();

    public DbSet<TransactionSetRow> TransactionSets => Set<TransactionSetRow>();

    public DbSet<FinancialTransactionRow> FinancialTransactions => Set<FinancialTransactionRow>();

    public DbSet<ClaimPaymentRow> ClaimPayments => Set<ClaimPaymentRow>();

    public DbSet<PayeeAccountViewRow> PayeeAccounts => Set<PayeeAccountViewRow>();

    public DbSet<SetApprovalRow> SetApprovals => Set<SetApprovalRow>();

    public DbSet<ReverificationRow> Reverifications => Set<ReverificationRow>();

    public DbSet<RecoveryRow> Recoveries => Set<RecoveryRow>();
    public DbSet<FsCaseRow> FsCases => Set<FsCaseRow>();
    public DbSet<FsStatementRow> FsStatements => Set<FsStatementRow>();
    public DbSet<FsStatementLineRow> FsStatementLines => Set<FsStatementLineRow>();
    public DbSet<MigrationImport.ClaimMigrationImportRow> MigrationImports => Set<MigrationImport.ClaimMigrationImportRow>();

    protected override string Schema => ClaimsModule.Schema;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        DsarRestrictionModel.Configure(modelBuilder);
        MigrationImport.ClaimMigrationModel.Configure(modelBuilder);

        modelBuilder.Entity<ClaimRow>(entity =>
        {
            entity.ToTable("claim", table =>
            {
                CommonChecks(table, "claim");
                table.HasCheckConstraint("ck_claim_status", "status IN ('DRAFT', 'OPEN', 'CLOSED')");
                table.HasCheckConstraint("ck_claim_sub_status", "sub_status IS NULL OR sub_status IN ('NEW', 'IN_PROGRESS', 'UNDER_INVESTIGATION', 'SETTLED')");
                table.HasCheckConstraint("ck_claim_outcome", "outcome IS NULL OR " + Codes.CheckSql<ClaimOutcomeCode>("outcome"));
                table.HasCheckConstraint("ck_claim_open_shape", "status <> 'OPEN' OR (sub_status IS NOT NULL AND outcome IS NULL AND closed_at IS NULL)");
                table.HasCheckConstraint("ck_claim_closed_shape", "status <> 'CLOSED' OR (sub_status IS NULL AND outcome IS NOT NULL AND closed_at IS NOT NULL)");
                table.HasCheckConstraint("ck_claim_snapshot_status", Codes.CheckSql<SnapshotStatus>("snapshot_status"));
                table.HasCheckConstraint("ck_claim_notice_after_loss", "notice_on >= loss_date");
                table.HasCheckConstraint("ck_claim_exposure_sequence", "last_exposure_sequence >= 0");
                table.HasCheckConstraint("ck_claim_transaction_sequence", "last_transaction_sequence >= 0");
                table.HasCheckConstraint("ck_claim_fault_pct", "fault_insured_pct IS NULL OR fault_insured_pct BETWEEN 0 AND 100");
                table.HasCheckConstraint("ck_claim_vehicle_count", "vehicle_count IS NULL OR vehicle_count >= 1");
            });
            entity.HasKey(e => e.ClaimId).HasName("pk_claim");
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimNumber).HasColumnName("claim_number");
            entity.Property(e => e.FaultInsuredPct).HasColumnName("fault_insured_pct").HasColumnType("numeric(5,2)");
            entity.Property(e => e.FaultSource).HasColumnName("fault_source");
            entity.Property(e => e.CounterpartyInsurerPartyId).HasColumnName("counterparty_insurer_party_id");
            entity.Property(e => e.JointAccidentReport).HasColumnName("joint_accident_report");
            entity.Property(e => e.VehicleCount).HasColumnName("vehicle_count");
            entity.Property(e => e.AccidentInGreece).HasColumnName("accident_in_greece");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.PolicyNumber).HasColumnName("policy_number");
            entity.Property(e => e.InsuredPartyId).HasColumnName("insured_party_id");
            entity.Property(e => e.SnapshotRef).HasColumnName("snapshot_ref");
            entity.Property(e => e.SnapshotSegmentId).HasColumnName("snapshot_segment_id");
            entity.Property(e => e.PolicyTermId).HasColumnName("policy_term_id");
            entity.HasIndex(e => e.PolicyTermId).HasDatabaseName("ix_claim_policy_term");
            entity.Property(e => e.SnapshotValidAt).HasColumnName("snapshot_valid_at").HasColumnType("timestamptz");
            entity.Property(e => e.SnapshotKnownAt).HasColumnName("snapshot_known_at").HasColumnType("timestamptz");
            entity.Property(e => e.SnapshotStatus).HasColumnName("snapshot_status");
            entity.Property(e => e.PolicyInForceAtLoss).HasColumnName("policy_in_force_at_loss");
            entity.Property(e => e.PolicyStatusAtLoss).HasColumnName("policy_status_at_loss");
            entity.Property(e => e.SnapshotCoverageCodes).HasColumnName("snapshot_coverage_codes");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.ProductVersion).HasColumnName("product_version");
            entity.Property(e => e.LineOfBusiness).HasColumnName("line_of_business");
            entity.Property(e => e.LossAt).HasColumnName("loss_at").HasColumnType("timestamptz");
            entity.Property(e => e.LossDate).HasColumnName("loss_date");
            entity.Property(e => e.NoticeOn).HasColumnName("notice_on");
            entity.Property(e => e.LossCause).HasColumnName("loss_cause");
            entity.Property(e => e.LossLocationEncrypted).HasColumnName("loss_location_encrypted");
            entity.Property(e => e.DescriptionEncrypted).HasColumnName("description_encrypted");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.ReceiptMedium).HasColumnName("receipt_medium");
            entity.Property(e => e.HandlingSegment).HasColumnName("handling_segment");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.SubStatus).HasColumnName("sub_status");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.CloseReasonCode).HasColumnName("close_reason_code");
            entity.Property(e => e.CoverageInQuestion).HasColumnName("coverage_in_question");
            entity.Property(e => e.DuplicateOfClaimId).HasColumnName("duplicate_of_claim_id");
            entity.Property(e => e.DuplicateReasonCode).HasColumnName("duplicate_reason_code");
            entity.Property(e => e.Handler).HasColumnName("handler");
            entity.Property(e => e.ReopenCount).HasColumnName("reopen_count");
            entity.Property(e => e.CatEventCode).HasColumnName("cat_event_code");
            entity.Property(e => e.Milestone).HasColumnName("milestone");
            entity.Property(e => e.MilestoneAt).HasColumnName("milestone_at").HasColumnType("timestamptz");
            entity.Property(e => e.LastExposureSequence).HasColumnName("last_exposure_sequence");
            entity.Property(e => e.LastTransactionSequence).HasColumnName("last_transaction_sequence");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimNumber }).IsUnique().HasDatabaseName("ux_claim_number");
            entity.HasIndex(e => new { e.LegalEntityId, e.PolicyId, e.LossDate }).HasDatabaseName("ix_claim_policy_loss_date");
            entity.HasIndex(e => new { e.LegalEntityId, e.PolicyNumber }).HasDatabaseName("ix_claim_policy_number");
            entity.HasIndex(e => new { e.LegalEntityId, e.InsuredPartyId }).HasDatabaseName("ix_claim_insured_party");
            entity.HasIndex(e => new { e.LegalEntityId, e.CatEventCode }).HasDatabaseName("ix_claim_cat_event").HasFilter("cat_event_code IS NOT NULL");
            entity.HasOne<ClaimRow>().WithMany().HasForeignKey(e => e.DuplicateOfClaimId).HasConstraintName("fk_claim_duplicate_of").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FnolSnapshotRow>(entity =>
        {
            entity.ToTable("fnol_snapshot", table => CommonChecks(table, "fnol_snapshot"));
            entity.HasKey(e => e.FnolId).HasName("pk_fnol_snapshot");
            entity.Property(e => e.FnolId).HasColumnName("fnol_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.ReporterPartyId).HasColumnName("reporter_party_id");
            entity.Property(e => e.PayloadEncrypted).HasColumnName("payload_encrypted");
            entity.Property(e => e.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
            entity.HasIndex(e => e.ClaimId).IsUnique().HasDatabaseName("ux_fnol_snapshot_claim");
            entity.HasOne<ClaimRow>().WithMany().HasForeignKey(e => e.ClaimId).HasConstraintName("fk_fnol_snapshot_claim").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FnolDraftRow>(entity =>
        {
            entity.ToTable("fnol_draft", table =>
            {
                CommonChecks(table, "fnol_draft");
                table.HasCheckConstraint("ck_fnol_draft_status", "status IN ('DRAFT', 'SUBMITTED', 'DISCARDED')");
                table.HasCheckConstraint("ck_fnol_draft_claim_shape", "(status = 'SUBMITTED') = (claim_id IS NOT NULL)");
            });
            entity.HasKey(e => e.DraftId).HasName("pk_fnol_draft");
            entity.Property(e => e.DraftId).HasColumnName("draft_id");
            MapCommon(entity);
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.PayloadEncrypted).HasColumnName("payload_encrypted");
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.CreatedBy, e.Status }).HasDatabaseName("ix_fnol_draft_owner");
            entity.HasOne<ClaimRow>().WithMany().HasForeignKey(e => e.ClaimId).HasConstraintName("fk_fnol_draft_claim").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CatEventRow>(entity =>
        {
            entity.ToTable("cat_event", table =>
            {
                CommonChecks(table, "cat_event");
                table.HasCheckConstraint("ck_cat_event_status", "status IN ('OPEN', 'CLOSED')");
                table.HasCheckConstraint("ck_cat_event_window", "window_to IS NULL OR window_to > window_from");
            });
            entity.HasKey(e => e.CatEventId).HasName("pk_cat_event");
            entity.Property(e => e.CatEventId).HasColumnName("cat_event_id");
            MapCommon(entity);
            entity.Property(e => e.CatCode).HasColumnName("cat_code");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Perils).HasColumnName("perils");
            entity.Property(e => e.Region).HasColumnName("region");
            entity.Property(e => e.WindowFrom).HasColumnName("window_from").HasColumnType("timestamptz");
            entity.Property(e => e.WindowTo).HasColumnName("window_to").HasColumnType("timestamptz");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.CloseReason).HasColumnName("close_reason");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.CatCode }).IsUnique().HasDatabaseName("ux_cat_event_code");
        });

        modelBuilder.Entity<CertificateRequestRow>(entity =>
        {
            entity.ToTable("certificate_request", table =>
            {
                CommonChecks(table, "certificate_request");
                table.HasCheckConstraint("ck_certificate_request_status", "status IN ('REQUESTED', 'ASSEMBLED', 'ISSUED')");
                table.HasCheckConstraint("ck_certificate_request_period", "period_to >= period_from");
                table.HasCheckConstraint("ck_certificate_request_issued", "status <> 'ISSUED' OR (certificate_number IS NOT NULL AND document_id IS NOT NULL AND issued_at IS NOT NULL)");
            });
            entity.HasKey(e => e.CertificateId).HasName("pk_certificate_request");
            entity.Property(e => e.CertificateId).HasColumnName("certificate_id");
            MapCommon(entity);
            entity.Property(e => e.RequesterPartyId).HasColumnName("requester_party_id");
            entity.Property(e => e.PolicyNumbers).HasColumnName("policy_numbers");
            entity.Property(e => e.PeriodFrom).HasColumnName("period_from");
            entity.Property(e => e.PeriodTo).HasColumnName("period_to");
            entity.Property(e => e.LookbackYears).HasColumnName("lookback_years");
            entity.Property(e => e.LegalStatus).HasColumnName("legal_status");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.ClaimsJson).HasColumnName("claims").HasColumnType("jsonb");
            entity.Property(e => e.CertificateNumber).HasColumnName("certificate_number");
            entity.Property(e => e.DocumentId).HasColumnName("document_id");
            entity.Property(e => e.IssuedAt).HasColumnName("issued_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.RequesterPartyId, e.CreatedAt }).HasDatabaseName("ix_certificate_request_requester");
            entity.HasIndex(e => new { e.LegalEntityId, e.CertificateNumber }).IsUnique().HasFilter("certificate_number IS NOT NULL").HasDatabaseName("ux_certificate_request_number");
        });

        modelBuilder.Entity<StatutoryOfferRow>(entity =>
        {
            entity.ToTable("statutory_offer", table =>
            {
                CommonChecks(table, "statutory_offer");
                table.HasCheckConstraint("ck_statutory_offer_kind", "kind IN ('REASONED_OFFER', 'REASONED_REPLY')");
                table.HasCheckConstraint("ck_statutory_offer_status", "status IN ('ISSUED', 'ACCEPTED', 'REPAIR_AGREED')");
                table.HasCheckConstraint("ck_statutory_offer_amount", "(kind = 'REASONED_OFFER') = (amount IS NOT NULL AND amount > 0 AND currency IS NOT NULL)");
                table.HasCheckConstraint("ck_statutory_offer_delivery", "delivered_at >= issued_at");
                table.HasCheckConstraint("ck_statutory_offer_accepted", "status <> 'ACCEPTED' OR (accepted_at IS NOT NULL AND payment_set_id IS NOT NULL)");
                table.HasCheckConstraint("ck_statutory_offer_repair", "status <> 'REPAIR_AGREED' OR (repair_agreed_at IS NOT NULL AND repair_clock_id IS NOT NULL)");
                table.HasCheckConstraint("ck_statutory_offer_reply_closed", "kind = 'REASONED_OFFER' OR status = 'ISSUED'");
            });
            entity.HasKey(e => e.OfferId).HasName("pk_statutory_offer");
            entity.Property(e => e.OfferId).HasColumnName("offer_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.ExposureId).HasColumnName("exposure_id");
            entity.Property(e => e.Kind).HasColumnName("kind");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Amount).HasColumnName("amount").HasColumnType("numeric(19,4)");
            entity.Property(e => e.Currency).HasColumnName("currency").HasColumnType("char(3)");
            entity.Property(e => e.IssuedAt).HasColumnName("issued_at").HasColumnType("timestamptz");
            entity.Property(e => e.DeliveredAt).HasColumnName("delivered_at").HasColumnType("timestamptz");
            entity.Property(e => e.DeliveryEvidenceId).HasColumnName("delivery_evidence_id");
            entity.Property(e => e.DocumentId).HasColumnName("document_id");
            entity.Property(e => e.ClockLegalStatus).HasColumnName("clock_legal_status");
            entity.Property(e => e.PaymentClockId).HasColumnName("payment_clock_id");
            entity.Property(e => e.RepairClockId).HasColumnName("repair_clock_id");
            entity.Property(e => e.AcceptedAt).HasColumnName("accepted_at").HasColumnType("timestamptz");
            entity.Property(e => e.RepairAgreedAt).HasColumnName("repair_agreed_at").HasColumnType("timestamptz");
            entity.Property(e => e.PaymentSetId).HasColumnName("payment_set_id");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId }).HasDatabaseName("ix_statutory_offer_claim");
            entity.HasIndex(e => e.ExposureId).IsUnique().HasFilter("kind = 'REASONED_OFFER'").HasDatabaseName("ux_statutory_offer_exposure");
        });

        modelBuilder.Entity<ServiceRequestRow>(entity =>
        {
            entity.ToTable("service_request", table =>
            {
                CommonChecks(table, "service_request");
                table.HasCheckConstraint("ck_service_request_type", "service_type IN ('REPAIRER', 'ASSESSOR', 'TOW')");
                table.HasCheckConstraint("ck_service_request_status", "status IN ('REQUESTED', 'ACCEPTED', 'COMPLETED', 'CANCELLED')");
                table.HasCheckConstraint("ck_service_request_estimate", "(estimate_amount IS NULL) = (estimate_currency IS NULL) AND (estimate_amount IS NULL OR estimate_amount > 0)");
                table.HasCheckConstraint("ck_service_request_accepted", "status NOT IN ('ACCEPTED', 'COMPLETED') OR accepted_at IS NOT NULL");
                table.HasCheckConstraint("ck_service_request_completed", "status <> 'COMPLETED' OR completed_at IS NOT NULL");
                table.HasCheckConstraint("ck_service_request_cancelled", "status <> 'CANCELLED' OR (cancelled_at IS NOT NULL AND cancel_reason IS NOT NULL)");
                table.HasCheckConstraint("ck_service_request_masked_iban", "masked_iban IS NULL OR masked_iban !~ '^[A-Z]{2}[0-9]{2}[A-Z0-9]{10,}$'");
            });
            entity.HasKey(e => e.ServiceId).HasName("pk_service_request");
            entity.Property(e => e.ServiceId).HasColumnName("service_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.ExposureId).HasColumnName("exposure_id");
            entity.Property(e => e.ServiceType).HasColumnName("service_type");
            entity.Property(e => e.VendorPartyId).HasColumnName("vendor_party_id");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.EstimateAmount).HasColumnName("estimate_amount").HasColumnType("numeric(19,4)");
            entity.Property(e => e.EstimateCurrency).HasColumnName("estimate_currency").HasColumnType("char(3)");
            entity.Property(e => e.ScheduledFor).HasColumnName("scheduled_for");
            entity.Property(e => e.PayeeAccountId).HasColumnName("payee_account_id");
            entity.Property(e => e.MaskedIban).HasColumnName("masked_iban");
            entity.Property(e => e.PayeeVerification).HasColumnName("payee_verification");
            entity.Property(e => e.CancelReason).HasColumnName("cancel_reason");
            entity.Property(e => e.RequestedAt).HasColumnName("requested_at").HasColumnType("timestamptz");
            entity.Property(e => e.AcceptedAt).HasColumnName("accepted_at").HasColumnType("timestamptz");
            entity.Property(e => e.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamptz");
            entity.Property(e => e.CancelledAt).HasColumnName("cancelled_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId, e.RequestedAt }).HasDatabaseName("ix_service_request_claim");
            entity.HasIndex(e => new { e.LegalEntityId, e.VendorPartyId }).HasDatabaseName("ix_service_request_vendor");
        });

        modelBuilder.Entity<ConversationRow>(entity =>
        {
            entity.ToTable("conversation", table =>
            {
                CommonChecks(table, "conversation");
                table.HasCheckConstraint("ck_conversation_channel", "channel IN ('EMAIL', 'SMS', 'LETTER')");
                table.HasCheckConstraint("ck_conversation_language", "language IN ('el', 'en')");
                table.HasCheckConstraint("ck_conversation_status", "status IN ('SCHEDULED', 'SENT', 'FAILED', 'CANCELLED')");
                table.HasCheckConstraint("ck_conversation_scheduled", "status <> 'SCHEDULED' OR scheduled_for IS NOT NULL");
                table.HasCheckConstraint("ck_conversation_sent", "status <> 'SENT' OR sent_at IS NOT NULL");
            });
            entity.HasKey(e => e.MessageId).HasName("pk_conversation");
            entity.Property(e => e.MessageId).HasColumnName("message_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.RecipientPartyId).HasColumnName("recipient_party_id");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.TemplateCode).HasColumnName("template_code");
            entity.Property(e => e.Language).HasColumnName("language");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.TextEncrypted).HasColumnName("text_encrypted");
            entity.Property(e => e.ScheduledFor).HasColumnName("scheduled_for").HasColumnType("timestamptz");
            entity.Property(e => e.SentAt).HasColumnName("sent_at").HasColumnType("timestamptz");
            entity.Property(e => e.DocumentId).HasColumnName("document_id");
            entity.Property(e => e.FailureReason).HasColumnName("failure_reason");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId, e.CreatedAt, e.MessageId }).HasDatabaseName("ix_conversation_claim");
            entity.HasIndex(e => new { e.LegalEntityId, e.ScheduledFor }).HasFilter("status = 'SCHEDULED'").HasDatabaseName("ix_conversation_due");
        });

        modelBuilder.Entity<DiaryEntryRow>(entity =>
        {
            entity.ToTable("diary_entry", table =>
            {
                CommonChecks(table, "diary_entry");
                table.HasCheckConstraint("ck_diary_entry_status", "status IN ('OPEN', 'DONE')");
                table.HasCheckConstraint("ck_diary_entry_done", "(status = 'DONE') = (completed_at IS NOT NULL)");
            });
            entity.HasKey(e => e.DiaryId).HasName("pk_diary_entry");
            entity.Property(e => e.DiaryId).HasColumnName("diary_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.DueDate).HasColumnName("due_date");
            entity.Property(e => e.Assignee).HasColumnName("assignee");
            entity.Property(e => e.Title).HasColumnName("title");
            entity.Property(e => e.NoteEncrypted).HasColumnName("note_encrypted");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.ActivityId).HasColumnName("activity_id");
            entity.Property(e => e.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId, e.DueDate }).HasDatabaseName("ix_diary_entry_claim");
        });

        modelBuilder.Entity<FraudScoreRow>(entity =>
        {
            entity.ToTable("fraud_score", table =>
            {
                CommonChecks(table, "fraud_score");
                table.HasCheckConstraint("ck_fraud_score_band", "band IN ('LOW', 'MEDIUM', 'HIGH')");
                table.HasCheckConstraint("ck_fraud_score_siu_status", "siu_status IS NULL OR siu_status IN ('OPEN', 'RELEASED', 'CONFIRMED')");
                table.HasCheckConstraint("ck_fraud_score_siu_outcome", "siu_outcome IS NULL OR siu_outcome IN ('NO_FRAUD', 'INCONCLUSIVE', 'FRAUD_CONFIRMED')");
                table.HasCheckConstraint("ck_fraud_score_siu_concluded", "(siu_status IN ('RELEASED', 'CONFIRMED')) = (siu_outcome IS NOT NULL AND concluded_at IS NOT NULL)");
                table.HasCheckConstraint("ck_fraud_score_siu_case", "(siu_status IS NULL) = (siu_case_id IS NULL)");
            });
            entity.HasKey(e => e.ScoreId).HasName("pk_fraud_score");
            entity.Property(e => e.ScoreId).HasColumnName("score_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.RuleVersion).HasColumnName("rule_version");
            entity.Property(e => e.RuleHash).HasColumnName("rule_hash");
            entity.Property(e => e.Score).HasColumnName("score");
            entity.Property(e => e.Threshold).HasColumnName("threshold");
            entity.Property(e => e.Band).HasColumnName("band");
            entity.Property(e => e.ThresholdExceeded).HasColumnName("threshold_exceeded");
            entity.Property(e => e.Indicators).HasColumnName("indicators").HasColumnType("jsonb");
            entity.Property(e => e.SiuCaseId).HasColumnName("siu_case_id");
            entity.Property(e => e.SiuActivityId).HasColumnName("siu_activity_id");
            entity.Property(e => e.SiuStatus).HasColumnName("siu_status");
            entity.Property(e => e.SiuOutcome).HasColumnName("siu_outcome");
            entity.Property(e => e.ConcludedAt).HasColumnName("concluded_at").HasColumnType("timestamptz");
            entity.Property(e => e.ConcludedBy).HasColumnName("concluded_by");
            entity.Property(e => e.ConclusionReasonEncrypted).HasColumnName("conclusion_reason_encrypted");
            entity.Property(e => e.ScoredAt).HasColumnName("scored_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId, e.ScoredAt }).HasDatabaseName("ix_fraud_score_claim");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId }).IsUnique().HasFilter("siu_status = 'OPEN'").HasDatabaseName("ux_fraud_score_siu_open");
        });

        modelBuilder.Entity<VendorRefRow>(entity =>
        {
            entity.ToTable("vendor_ref", table => CommonChecks(table, "vendor_ref"));
            entity.HasKey(e => e.VendorRefId).HasName("pk_vendor_ref");
            entity.Property(e => e.VendorRefId).HasColumnName("vendor_ref_id");
            MapCommon(entity);
            entity.Property(e => e.VendorPartyId).HasColumnName("vendor_party_id");
            entity.Property(e => e.VendorName).HasColumnName("vendor_name");
            entity.Property(e => e.PayeeAccountId).HasColumnName("payee_account_id");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.VendorPartyId }).IsUnique().HasDatabaseName("ux_vendor_ref_party");
        });

        modelBuilder.Entity<VendorInvoiceRow>(entity =>
        {
            entity.ToTable("vendor_invoice", table =>
            {
                CommonChecks(table, "vendor_invoice");
                table.HasCheckConstraint("ck_vendor_invoice_status", "status IN ('SUBMITTED', 'REFERRED', 'APPROVED', 'REJECTED')");
                table.HasCheckConstraint("ck_vendor_invoice_amount", "amount > 0 AND currency = 'EUR'");
                table.HasCheckConstraint("ck_vendor_invoice_referral", "referral_reason IS NULL OR referral_reason IN ('OVER_ESTIMATE', 'NO_ESTIMATE')");
                table.HasCheckConstraint("ck_vendor_invoice_referred", "status <> 'REFERRED' OR referral_reason IS NOT NULL");
                table.HasCheckConstraint("ck_vendor_invoice_decided", "status NOT IN ('APPROVED', 'REJECTED') OR (decided_at IS NOT NULL AND decided_by IS NOT NULL)");
                table.HasCheckConstraint("ck_vendor_invoice_approved", "(status = 'APPROVED') = (set_id IS NOT NULL)");
                table.HasCheckConstraint("ck_vendor_invoice_rejected", "(status = 'REJECTED') = (reject_reason IS NOT NULL)");
            });
            entity.HasKey(e => e.InvoiceId).HasName("pk_vendor_invoice");
            entity.Property(e => e.InvoiceId).HasColumnName("invoice_id");
            MapCommon(entity);
            entity.Property(e => e.ServiceId).HasColumnName("service_id");
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.VendorPartyId).HasColumnName("vendor_party_id");
            entity.Property(e => e.InvoiceNumber).HasColumnName("invoice_number");
            entity.Property(e => e.InvoiceDate).HasColumnName("invoice_date");
            entity.Property(e => e.Amount).HasColumnName("amount").HasColumnType("numeric(19,4)");
            entity.Property(e => e.Currency).HasColumnName("currency").HasColumnType("char(3)");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.ReferralReason).HasColumnName("referral_reason");
            entity.Property(e => e.RejectReason).HasColumnName("reject_reason");
            entity.Property(e => e.SetId).HasColumnName("set_id");
            entity.Property(e => e.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecidedBy).HasColumnName("decided_by");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.VendorPartyId, e.InvoiceNumber }).IsUnique().HasDatabaseName("ux_vendor_invoice_number");
            entity.HasIndex(e => new { e.LegalEntityId, e.ServiceId }).HasDatabaseName("ix_vendor_invoice_service");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId }).HasDatabaseName("ix_vendor_invoice_claim");
            entity.HasIndex(e => e.SetId).IsUnique().HasFilter("set_id IS NOT NULL").HasDatabaseName("ux_vendor_invoice_set");
        });

        modelBuilder.Entity<ClaimantRow>(entity =>
        {
            entity.ToTable("claimant", table =>
            {
                CommonChecks(table, "claimant");
                table.HasCheckConstraint("ck_claimant_type", Codes.CheckSql<ClaimantType>("claimant_type"));
            });
            entity.HasKey(e => e.ClaimantId).HasName("pk_claimant");
            entity.Property(e => e.ClaimantId).HasColumnName("claimant_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.ClaimantType).HasColumnName("claimant_type");
            entity.HasIndex(e => new { e.ClaimId, e.PartyId }).IsUnique().HasDatabaseName("ux_claimant_claim_party");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId }).HasDatabaseName("ix_claimant_party");
            entity.HasOne<ClaimRow>().WithMany().HasForeignKey(e => e.ClaimId).HasConstraintName("fk_claimant_claim").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IncidentRow>(entity =>
        {
            entity.ToTable("incident", table =>
            {
                CommonChecks(table, "incident");
                table.HasCheckConstraint("ck_incident_type", "incident_type IN ('VEHICLE', 'PROPERTY', 'INJURY', 'LIABILITY')");
            });
            entity.HasKey(e => e.IncidentId).HasName("pk_incident");
            entity.Property(e => e.IncidentId).HasColumnName("incident_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.IncidentType).HasColumnName("incident_type");
            entity.Property(e => e.VehicleRef).HasColumnName("vehicle_ref");
            entity.Property(e => e.Drivable).HasColumnName("drivable");
            entity.Property(e => e.DamageAreas).HasColumnName("damage_areas");
            entity.HasIndex(e => e.ClaimId).HasDatabaseName("ix_incident_claim");
            entity.HasOne<ClaimRow>().WithMany().HasForeignKey(e => e.ClaimId).HasConstraintName("fk_incident_claim").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExposureRow>(entity =>
        {
            entity.ToTable("exposure", table =>
            {
                CommonChecks(table, "exposure");
                table.HasCheckConstraint("ck_exposure_status", "status IN ('OPEN', 'CLOSED')");
                table.HasCheckConstraint("ck_exposure_sub_status", "sub_status IS NULL OR sub_status IN ('NEW', 'IN_PROGRESS')");
                table.HasCheckConstraint("ck_exposure_open_shape", "status <> 'OPEN' OR (sub_status IS NOT NULL AND outcome IS NULL AND closed_at IS NULL)");
                table.HasCheckConstraint("ck_exposure_closed_shape", "status <> 'CLOSED' OR (sub_status IS NULL AND outcome IS NOT NULL AND closed_at IS NOT NULL)");
                table.HasCheckConstraint("ck_exposure_outcome", "outcome IS NULL OR " + Codes.CheckSql<ClaimOutcomeCode>("outcome"));
                table.HasCheckConstraint("ck_exposure_indication", Codes.CheckSql<CoverageIndicationCode>("coverage_indication"));
                table.HasCheckConstraint("ck_exposure_decision", Codes.CheckSql<CoverageDecisionCode>("coverage_decision"));
                table.HasCheckConstraint("ck_exposure_sequence", "sequence >= 1");
            });
            entity.HasKey(e => e.ExposureId).HasName("pk_exposure");
            entity.Property(e => e.ExposureId).HasColumnName("exposure_id");
            MapCommon(entity);
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.ExposureNumber).HasColumnName("exposure_number");
            entity.Property(e => e.StatutoryClocks).HasColumnName("statutory_clocks").HasDefaultValue("NOT_TRACKED");
            entity.Property(e => e.Sequence).HasColumnName("sequence");
            entity.Property(e => e.Kind).HasColumnName("kind");
            entity.Property(e => e.CoverageCode).HasColumnName("coverage_code");
            entity.Property(e => e.ClaimantId).HasColumnName("claimant_id");
            entity.Property(e => e.IncidentId).HasColumnName("incident_id");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.SubStatus).HasColumnName("sub_status");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.CoverageIndication).HasColumnName("coverage_indication");
            entity.Property(e => e.CoverageDecision).HasColumnName("coverage_decision");
            entity.Property(e => e.DuplicateReason).HasColumnName("duplicate_reason");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.ClaimId, e.Sequence }).IsUnique().HasDatabaseName("ux_exposure_claim_sequence");
            entity.HasIndex(e => new { e.LegalEntityId, e.ExposureNumber }).IsUnique().HasDatabaseName("ux_exposure_number");

            // REQ-CLM-063: one open exposure per (coverage, claimant, incident) unless a reason is recorded; a race loses with CLM-ERR-EXPOSURE-DUPLICATE.
            entity.HasIndex(e => new { e.ClaimId, e.CoverageCode, e.ClaimantId, e.IncidentId }).IsUnique().AreNullsDistinct(false)
                .HasFilter("status = 'OPEN' AND duplicate_reason IS NULL").HasDatabaseName("ux_exposure_open_coverage_claimant_incident");
            entity.HasOne<ClaimRow>().WithMany().HasForeignKey(e => e.ClaimId).HasConstraintName("fk_exposure_claim").OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ClaimantRow>().WithMany().HasForeignKey(e => e.ClaimantId).HasConstraintName("fk_exposure_claimant").OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IncidentRow>().WithMany().HasForeignKey(e => e.IncidentId).HasConstraintName("fk_exposure_incident").OnDelete(DeleteBehavior.Restrict);
        });

        MapFinancials(modelBuilder);
        ReverificationModel.Map(modelBuilder);
        RecoveryModel.Map(modelBuilder);
    }

    private static void MapFinancials(ModelBuilder modelBuilder) => ClaimsFinancialModel.Map(modelBuilder);

    internal static void CommonChecks(TableBuilder table, string name)
    {
        table.HasCheckConstraint($"ck_{name}_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
        table.HasCheckConstraint($"ck_{name}_record_version", "record_version >= 1");
    }

    internal static void MapCommon<T>(EntityTypeBuilder<T> entity)
        where T : ClaimsRow
    {
        entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
        entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasColumnType("char(2)");
        entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        entity.Property(e => e.CreatedBy).HasColumnName("created_by");
        entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add … --project src/CoreIns.Modules.Claims</c> (no connection opened).</summary>
internal sealed class ClaimsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ClaimsDbContext>
{
    public ClaimsDbContext CreateDbContext(string[] args) =>
        new(ModuleDbContextRegistration.MigrationOptions<ClaimsDbContext>("Host=localhost;Database=coreins_design;Username=design", ClaimsModule.Schema));
}
