using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoreIns.Modules.Data.Persistence;

/// <summary>
/// The Data module's EF Core context (schema <c>dat</c>). SL6-DAT-CORE builds only the subject-key / crypto-shred tables,
/// the erasure idempotency ledger, the minimal model registry and bias reports. No lakehouse, marts or analytics.
/// </summary>
internal sealed class DataDbContext(DbContextOptions<DataDbContext> options) : ModuleDbContext(options)
{
    public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();

    public DbSet<SubjectFactRow> SubjectFacts => Set<SubjectFactRow>();

    public DbSet<ErasureRequestRow> ErasureRequests => Set<ErasureRequestRow>();

    public DbSet<ModelRow> Models => Set<ModelRow>();

    public DbSet<BiasReportRow> BiasReports => Set<BiasReportRow>();

    public DbSet<ModelTransitionRow> ModelTransitions => Set<ModelTransitionRow>();

    public DbSet<ModelMetricRow> ModelMetrics => Set<ModelMetricRow>();

    public DbSet<DataContractRow> DataContracts => Set<DataContractRow>();

    public DbSet<EventLedgerRow> EventLedger => Set<EventLedgerRow>();

    public DbSet<QuarantineRow> Quarantine => Set<QuarantineRow>();

    public DbSet<ProjectedEventRow> ProjectedEvents => Set<ProjectedEventRow>();

    public DbSet<FactPolicyTermRow> FactPolicyTerms => Set<FactPolicyTermRow>();

    public DbSet<FactPremiumRow> FactPremiums => Set<FactPremiumRow>();

    public DbSet<FactClaimMovementRow> FactClaimMovements => Set<FactClaimMovementRow>();

    public DbSet<MartRunRow> MartRuns => Set<MartRunRow>();

    public DbSet<MartFigureRow> MartFigures => Set<MartFigureRow>();

    public DbSet<MartAdjustmentRow> MartAdjustments => Set<MartAdjustmentRow>();

    public DbSet<MartSignOffRow> MartSignOffs => Set<MartSignOffRow>();

    public DbSet<ActuarialInputSetRow> ActuarialInputSets => Set<ActuarialInputSetRow>();

    public DbSet<ActuarialRunRow> ActuarialRuns => Set<ActuarialRunRow>();

    public DbSet<ScrResultSetRow> ScrResultSets => Set<ScrResultSetRow>();

    public DbSet<PurposeGrantRow> PurposeGrants => Set<PurposeGrantRow>();

    public DbSet<SubjectLinkRow> SubjectLinks => Set<SubjectLinkRow>();

    protected override string Schema => DataModule.Schema;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<SubjectKeyRow>(e =>
        {
            e.ToTable("subject_key", t => t.HasCheckConstraint("ck_subject_key_destroyed", "destroyed_at IS NULL OR key_material IS NULL"));
            e.HasKey(x => x.SubjectToken).HasName("pk_subject_key");
            e.Property(x => x.SubjectToken).HasColumnName("subject_token");
            e.Property(x => x.KeyId).HasColumnName("key_id");
            // Wrapped under the platform KEK (SubjectKeyProtector); a legacy raw 32-byte value stays readable and is re-wrapped on the next fact write.
            e.Property(x => x.KeyMaterial).HasColumnName("key_material");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.Property(x => x.DestroyedAt).HasColumnName("destroyed_at").HasColumnType("timestamptz");
            e.Property(x => x.RestrictedAt).HasColumnName("restricted_at").HasColumnType("timestamptz");
        });

        modelBuilder.Entity<SubjectFactRow>(e =>
        {
            e.ToTable("subject_fact");
            e.HasKey(x => x.FactId).HasName("pk_subject_fact");
            e.Property(x => x.FactId).HasColumnName("fact_id");
            e.Property(x => x.SubjectToken).HasColumnName("subject_token");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.FactKey).HasColumnName("fact_key");
            e.Property(x => x.Cipher).HasColumnName("cipher");
            e.Property(x => x.Blanked).HasColumnName("blanked");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(x => x.SubjectToken).HasDatabaseName("ix_subject_fact_subject");
        });

        modelBuilder.Entity<ErasureRequestRow>(e =>
        {
            e.ToTable("erasure_request");
            e.HasKey(x => x.RequestId).HasName("pk_erasure_request");
            e.Property(x => x.RequestId).HasColumnName("request_id");
            e.Property(x => x.SubjectToken).HasColumnName("subject_token");
            e.Property(x => x.DsarRef).HasColumnName("dsar_ref");
            e.Property(x => x.Result).HasColumnName("result").HasColumnType("jsonb");
            e.Property(x => x.ExecutedAt).HasColumnName("executed_at").HasColumnType("timestamptz");
        });

        modelBuilder.Entity<ModelRow>(e =>
        {
            e.ToTable("model", t => t.HasCheckConstraint("ck_model_status", "status IN ('DRAFT','IN_VALIDATION','APPROVED','ACTIVE','SUSPENDED','RETIRED')"));
            e.HasKey(x => x.ModelId).HasName("pk_model");
            e.Property(x => x.ModelId).HasColumnName("model_id");
            e.Property(x => x.FeatureKey).HasColumnName("feature_key");
            e.Property(x => x.Version).HasColumnName("version");
            e.Property(x => x.Card).HasColumnName("card").HasColumnType("jsonb");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.SuspendedReason).HasColumnName("suspended_reason");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.SubmittedBy).HasColumnName("submitted_by");
            e.Property(x => x.ValidatedBy).HasColumnName("validated_by");
            e.Property(x => x.ValidationOutcome).HasColumnName("validation_outcome");
            e.Property(x => x.ValidationFindings).HasColumnName("validation_findings");
            e.Property(x => x.ApprovedBy).HasColumnName("approved_by");
            e.Property(x => x.EffectiveDate).HasColumnName("effective_date").HasColumnType("date");
            e.Property(x => x.RetiredReason).HasColumnName("retired_reason");
            e.Property(x => x.DriftFlagged).HasColumnName("drift_flagged");
            e.Property(x => x.DriftReason).HasColumnName("drift_reason");
            e.HasIndex(x => new { x.FeatureKey, x.Version }).IsUnique().HasDatabaseName("ux_model_feature_version");
        });

        modelBuilder.Entity<ModelTransitionRow>(e =>
        {
            e.ToTable("model_transition");
            e.HasKey(x => x.TransitionId).HasName("pk_model_transition");
            e.Property(x => x.TransitionId).HasColumnName("transition_id");
            e.Property(x => x.ModelId).HasColumnName("model_id");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.ActorKey).HasColumnName("actor_key");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.At).HasColumnName("at").HasColumnType("timestamptz");
            e.HasIndex(x => x.ModelId).HasDatabaseName("ix_model_transition_model");
        });

        modelBuilder.Entity<ModelMetricRow>(e =>
        {
            e.ToTable("model_metric");
            e.HasKey(x => x.MetricId).HasName("pk_model_metric");
            e.Property(x => x.MetricId).HasColumnName("metric_id");
            e.Property(x => x.ModelId).HasColumnName("model_id");
            e.Property(x => x.Metric).HasColumnName("metric");
            e.Property(x => x.Value).HasColumnName("value").HasColumnType("numeric(18,6)");
            e.Property(x => x.Threshold).HasColumnName("threshold").HasColumnType("numeric(18,6)");
            e.Property(x => x.Breached).HasColumnName("breached");
            e.Property(x => x.SampleSize).HasColumnName("sample_size");
            e.Property(x => x.WindowFrom).HasColumnName("window_from").HasColumnType("timestamptz");
            e.Property(x => x.WindowTo).HasColumnName("window_to").HasColumnType("timestamptz");
            e.Property(x => x.BreachId).HasColumnName("breach_id");
            e.Property(x => x.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.ModelId, x.RecordedAt }).HasDatabaseName("ix_model_metric_model_time");
        });

        modelBuilder.Entity<BiasReportRow>(e =>
        {
            e.ToTable("bias_report");
            e.HasKey(x => x.BiasReportId).HasName("pk_bias_report");
            e.Property(x => x.BiasReportId).HasColumnName("bias_report_id");
            e.Property(x => x.ModelId).HasColumnName("model_id");
            e.Property(x => x.FeatureKey).HasColumnName("feature_key");
            e.Property(x => x.Metric).HasColumnName("metric");
            e.Property(x => x.ProxyGroup).HasColumnName("proxy_group");
            e.Property(x => x.Ratio).HasColumnName("ratio").HasColumnType("numeric(12,6)");
            e.Property(x => x.SampleSize).HasColumnName("sample_size");
            e.Property(x => x.Breached).HasColumnName("breached");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        });

        modelBuilder.Entity<DataContractRow>(e =>
        {
            e.ToTable("data_contract");
            e.HasKey(x => x.ContractId).HasName("pk_data_contract");
            e.Property(x => x.ContractId).HasColumnName("contract_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Major).HasColumnName("major");
            e.Property(x => x.Minor).HasColumnName("minor");
            e.Property(x => x.Producer).HasColumnName("producer");
            e.Property(x => x.Document).HasColumnName("document").HasColumnType("jsonb");
            e.Property(x => x.Compatibility).HasColumnName("compatibility").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.Name, x.Major, x.Minor }).IsUnique().HasDatabaseName("ux_data_contract_version");
        });

        // rpt_raw (bronze) layer: the append-only ledger of ingested events and the quarantine of refused ones.
        modelBuilder.Entity<EventLedgerRow>(e =>
        {
            e.ToTable("event_ledger", DataModule.ReportingRawSchema);
            e.HasKey(x => x.EventId).HasName("pk_event_ledger");
            e.Property(x => x.EventId).HasColumnName("event_id");
            e.Property(x => x.RegistryName).HasColumnName("registry_name");
            e.Property(x => x.EventType).HasColumnName("event_type");
            e.Property(x => x.Producer).HasColumnName("producer");
            e.Property(x => x.SchemaVersion).HasColumnName("schema_version");
            e.Property(x => x.AggregateType).HasColumnName("aggregate_type");
            e.Property(x => x.AggregateId).HasColumnName("aggregate_id");
            e.Property(x => x.AggregateSequence).HasColumnName("aggregate_sequence");
            e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
            e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
            e.Property(x => x.Origin).HasColumnName("origin");
            e.Property(x => x.Envelope).HasColumnName("envelope").HasColumnType("jsonb");
            e.Property(x => x.ReceivedAt).HasColumnName("received_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.RegistryName, x.OccurredAt }).HasDatabaseName("ix_event_ledger_registry_occurred");
        });

        modelBuilder.Entity<QuarantineRow>(e =>
        {
            e.ToTable("quarantine", DataModule.ReportingRawSchema, t => t.HasCheckConstraint("ck_quarantine_status", "status IN ('QUARANTINED','RELEASED')"));
            e.HasKey(x => x.QuarantineId).HasName("pk_quarantine");
            e.Property(x => x.QuarantineId).HasColumnName("quarantine_id");
            e.Property(x => x.EventId).HasColumnName("event_id");
            e.Property(x => x.RegistryName).HasColumnName("registry_name");
            e.Property(x => x.Reasons).HasColumnName("reasons").HasColumnType("jsonb");
            e.Property(x => x.Envelope).HasColumnName("envelope").HasColumnType("jsonb");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.ReceivedAt).HasColumnName("received_at").HasColumnType("timestamptz");
            e.Property(x => x.ReleasedAt).HasColumnName("released_at").HasColumnType("timestamptz");
            e.HasIndex(x => x.EventId).IsUnique().HasDatabaseName("ux_quarantine_event");
            e.HasIndex(x => new { x.Status, x.RegistryName }).HasDatabaseName("ix_quarantine_status");
        });

        // rpt_conformed (silver) layer: bitemporal facts projected from the raw ledger (BO-DAT-02).
        modelBuilder.Entity<ProjectedEventRow>(e =>
        {
            e.ToTable("projected_event", DataModule.ReportingConformedSchema);
            e.HasKey(x => x.EventId).HasName("pk_projected_event");
            e.Property(x => x.EventId).HasColumnName("event_id");
            e.Property(x => x.ProjectedAt).HasColumnName("projected_at").HasColumnType("timestamptz");
        });

        modelBuilder.Entity<FactPolicyTermRow>(e =>
        {
            e.ToTable("fact_policy_term", DataModule.ReportingConformedSchema);
            e.HasKey(x => x.RowId).HasName("pk_fact_policy_term");
            MapFact(e);
            e.Property(x => x.PolicyId).HasColumnName("policy_id");
            e.Property(x => x.TermId).HasColumnName("term_id");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.PostcodeArea).HasColumnName("postcode_area");
            e.Property(x => x.SumInsured).HasColumnName("sum_insured").HasColumnType("numeric(20,2)");
            e.Property(x => x.SumInsuredCurrency).HasColumnName("sum_insured_currency");
            e.HasIndex(x => new { x.LegalEntity, x.TermId }).HasDatabaseName("ix_fact_policy_term_term");
        });

        modelBuilder.Entity<FactPremiumRow>(e =>
        {
            e.ToTable("fact_premium", DataModule.ReportingConformedSchema);
            e.HasKey(x => x.RowId).HasName("pk_fact_premium");
            MapFact(e);
            e.Property(x => x.InvoiceId).HasColumnName("invoice_id");
            e.Property(x => x.TermId).HasColumnName("term_id");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.Amount).HasColumnName("amount").HasColumnType("numeric(18,2)");
            e.Property(x => x.Currency).HasColumnName("currency");
            e.HasIndex(x => new { x.LegalEntity, x.InvoiceId, x.Category }).HasDatabaseName("ix_fact_premium_key");
        });

        MapMarts(modelBuilder);

        modelBuilder.Entity<FactClaimMovementRow>(e =>
        {
            e.ToTable("fact_claim_movement", DataModule.ReportingConformedSchema);
            e.HasKey(x => x.RowId).HasName("pk_fact_claim_movement");
            MapFact(e);
            e.Property(x => x.ClaimId).HasColumnName("claim_id");
            e.Property(x => x.MovementKey).HasColumnName("movement_key");
            e.Property(x => x.MovementType).HasColumnName("movement_type");
            e.Property(x => x.Amount).HasColumnName("amount").HasColumnType("numeric(18,2)");
            e.Property(x => x.Currency).HasColumnName("currency");
            e.Property(x => x.PolicyTermId).HasColumnName("policy_term_id");
            e.HasIndex(x => new { x.LegalEntity, x.MovementKey }).HasDatabaseName("ix_fact_claim_movement_key");
        });
    }

    private static void MapMarts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MartRunRow>(e =>
        {
            e.ToTable("mart_run", DataModule.ReportingMartSchema);
            e.HasKey(x => x.RunId).HasName("pk_mart_run");
            e.Property(x => x.RunId).HasColumnName("run_id");
            e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
            e.Property(x => x.MartCode).HasColumnName("mart_code");
            e.Property(x => x.Period).HasColumnName("period");
            e.Property(x => x.ProductCode).HasColumnName("product_code");
            e.Property(x => x.ValidAt).HasColumnName("valid_at").HasColumnType("timestamptz");
            e.Property(x => x.KnownAt).HasColumnName("known_at").HasColumnType("timestamptz");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.DefinitionVersion).HasColumnName("definition_version");
            e.Property(x => x.LegalStatus).HasColumnName("legal_status");
            e.Property(x => x.SnapshotHash).HasColumnName("snapshot_hash");
            e.Property(x => x.SnapshotKey).HasColumnName("snapshot_key");
            e.Property(x => x.FigureCount).HasColumnName("figure_count");
            e.Property(x => x.SourceRowCount).HasColumnName("source_row_count");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.LegalEntity, x.MartCode, x.CreatedAt }).HasDatabaseName("ix_mart_run_entity_mart");
        });

        modelBuilder.Entity<MartFigureRow>(e =>
        {
            e.ToTable("mart_figure", DataModule.ReportingMartSchema);
            e.HasKey(x => x.FigureId).HasName("pk_mart_figure");
            e.Property(x => x.FigureId).HasColumnName("figure_id");
            e.Property(x => x.RunId).HasColumnName("run_id");
            e.Property(x => x.FigureKey).HasColumnName("figure_key");
            e.Property(x => x.ProductCode).HasColumnName("product_code");
            e.Property(x => x.PeriodMonth).HasColumnName("period_month");
            e.Property(x => x.Dimension).HasColumnName("dimension");
            e.Property(x => x.Metric).HasColumnName("metric");
            e.Property(x => x.Value).HasColumnName("value").HasColumnType("numeric(20,4)");
            e.Property(x => x.Unit).HasColumnName("unit");
            e.Property(x => x.SourceCount).HasColumnName("source_count");
            e.HasIndex(x => new { x.RunId, x.FigureKey }).IsUnique().HasDatabaseName("ux_mart_figure_run_key");
            e.HasOne<MartRunRow>().WithMany().HasForeignKey(x => x.RunId).HasConstraintName("fk_mart_figure_run");
        });

        modelBuilder.Entity<MartAdjustmentRow>(e =>
        {
            e.ToTable("mart_adjustment", DataModule.ReportingMartSchema);
            e.HasKey(x => x.AdjustmentId).HasName("pk_mart_adjustment");
            e.Property(x => x.AdjustmentId).HasColumnName("adjustment_id");
            e.Property(x => x.RunId).HasColumnName("run_id");
            e.Property(x => x.FigureKey).HasColumnName("figure_key");
            e.Property(x => x.Amount).HasColumnName("amount").HasColumnType("numeric(20,4)");
            e.Property(x => x.Currency).HasColumnName("currency");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.EvidenceRef).HasColumnName("evidence_ref");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.RunId, x.CreatedAt }).HasDatabaseName("ix_mart_adjustment_run");
            e.HasOne<MartRunRow>().WithMany().HasForeignKey(x => x.RunId).HasConstraintName("fk_mart_adjustment_run");
        });

        modelBuilder.Entity<MartSignOffRow>(e =>
        {
            e.ToTable("mart_signoff", DataModule.ReportingMartSchema);
            e.HasKey(x => x.SignOffId).HasName("pk_mart_signoff");
            e.Property(x => x.SignOffId).HasColumnName("signoff_id");
            e.Property(x => x.RunId).HasColumnName("run_id");
            e.Property(x => x.SnapshotHash).HasColumnName("snapshot_hash");
            e.Property(x => x.AdjustmentsHash).HasColumnName("adjustments_hash");
            e.Property(x => x.BoundHash).HasColumnName("bound_hash");
            e.Property(x => x.Comment).HasColumnName("comment");
            e.Property(x => x.SignedBy).HasColumnName("signed_by");
            e.Property(x => x.SignedAt).HasColumnName("signed_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.RunId, x.SignedAt }).HasDatabaseName("ix_mart_signoff_run");
            e.HasOne<MartRunRow>().WithMany().HasForeignKey(x => x.RunId).HasConstraintName("fk_mart_signoff_run");
        });

        modelBuilder.Entity<ActuarialInputSetRow>(e =>
        {
            e.ToTable("actuarial_input_set");
            e.HasKey(x => x.InputSetId).HasName("pk_actuarial_input_set");
            e.Property(x => x.InputSetId).HasColumnName("input_set_id");
            e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
            e.Property(x => x.ValuationDate).HasColumnName("valuation_date").HasColumnType("date");
            e.Property(x => x.ModelVersion).HasColumnName("model_version");
            e.Property(x => x.ModelId).HasColumnName("model_id");
            e.Property(x => x.ExtractId).HasColumnName("extract_id");
            e.Property(x => x.PolicyRowCount).HasColumnName("policy_row_count");
            e.Property(x => x.ClaimRowCount).HasColumnName("claim_row_count");
            e.Property(x => x.PolicySha256).HasColumnName("policy_sha256");
            e.Property(x => x.ClaimSha256).HasColumnName("claim_sha256");
            e.Property(x => x.LrcBalance).HasColumnName("lrc_balance").HasColumnType("numeric(20,2)");
            e.Property(x => x.LicBalance).HasColumnName("lic_balance").HasColumnType("numeric(20,2)");
            e.Property(x => x.Attestation).HasColumnName("attestation");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.LegalEntity, x.ValuationDate }).HasDatabaseName("ix_actuarial_input_set_entity_date");
        });

        modelBuilder.Entity<ActuarialRunRow>(e =>
        {
            e.ToTable("actuarial_run", t => t.HasCheckConstraint("ck_actuarial_run_status", "status IN ('OPEN','RESULT_INVALID','RESULT_SUBMITTED','SUPERSEDED')"));
            e.HasKey(x => x.RunId).HasName("pk_actuarial_run");
            e.Property(x => x.RunId).HasColumnName("run_id");
            e.Property(x => x.InputSetId).HasColumnName("input_set_id");
            e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
            e.Property(x => x.ValuationDate).HasColumnName("valuation_date").HasColumnType("date");
            e.Property(x => x.ModelVersion).HasColumnName("model_version");
            e.Property(x => x.ExtractId).HasColumnName("extract_id");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.FinResultSetId).HasColumnName("fin_result_set_id");
            e.Property(x => x.RunAttestation).HasColumnName("run_attestation");
            e.Property(x => x.ResultAttestation).HasColumnName("result_attestation");
            e.Property(x => x.SupersedeReason).HasColumnName("supersede_reason");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            e.Property(x => x.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            e.HasIndex(x => new { x.LegalEntity, x.ValuationDate }).IsUnique().HasFilter("status <> 'SUPERSEDED'").HasDatabaseName("ux_actuarial_run_open_date");
            e.HasOne<ActuarialInputSetRow>().WithMany().HasForeignKey(x => x.InputSetId).HasConstraintName("fk_actuarial_run_input_set");
        });

        modelBuilder.Entity<ScrResultSetRow>(e =>
        {
            e.ToTable("scr_result_set", t => t.HasCheckConstraint("ck_scr_result_set_status", "status IN ('SUBMITTED','INCOMPLETE','ACCEPTED')"));
            e.HasKey(x => x.ResultSetId).HasName("pk_scr_result_set");
            e.Property(x => x.ResultSetId).HasColumnName("result_set_id");
            e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
            e.Property(x => x.Period).HasColumnName("period");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.DataPoints).HasColumnName("data_points").HasColumnType("jsonb");
            e.Property(x => x.Findings).HasColumnName("findings").HasColumnType("jsonb");
            e.Property(x => x.FileSha256).HasColumnName("file_sha256");
            e.Property(x => x.LegalStatus).HasColumnName("legal_status");
            e.Property(x => x.PreparerAttestation).HasColumnName("preparer_attestation");
            e.Property(x => x.PreparedBy).HasColumnName("prepared_by");
            e.Property(x => x.PreparedOnBehalfOf).HasColumnName("prepared_on_behalf_of");
            e.Property(x => x.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
            e.Property(x => x.AcceptedBy).HasColumnName("accepted_by");
            e.Property(x => x.AcceptedAt).HasColumnName("accepted_at").HasColumnType("timestamptz");
            e.Property(x => x.AcceptComment).HasColumnName("accept_comment");
            e.Property(x => x.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            e.HasIndex(x => new { x.LegalEntity, x.Period, x.SubmittedAt }).HasDatabaseName("ix_scr_result_set_entity_period");
        });

        modelBuilder.Entity<PurposeGrantRow>(e =>
        {
            e.ToTable("purpose_grant", t =>
            {
                t.HasCheckConstraint("ck_purpose_grant_status", "status IN ('REQUESTED','ACTIVE','REJECTED','REVOKED')");
                t.HasCheckConstraint("ck_purpose_grant_second_person", "decided_by IS NULL OR (decided_by <> requested_by AND decided_by <> grantee)");
            });
            e.HasKey(x => x.GrantId).HasName("pk_purpose_grant");
            e.Property(x => x.GrantId).HasColumnName("grant_id");
            e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
            e.Property(x => x.Purpose).HasColumnName("purpose");
            e.Property(x => x.DataSet).HasColumnName("data_set");
            e.Property(x => x.Columns).HasColumnName("columns");
            e.Property(x => x.Grantee).HasColumnName("grantee");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.RequestedBy).HasColumnName("requested_by");
            e.Property(x => x.RequestedOnBehalfOf).HasColumnName("requested_on_behalf_of");
            e.Property(x => x.RequestedAt).HasColumnName("requested_at").HasColumnType("timestamptz");
            e.Property(x => x.DecidedBy).HasColumnName("decided_by");
            e.Property(x => x.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            e.Property(x => x.DecisionNote).HasColumnName("decision_note");
            e.Property(x => x.RevokedBy).HasColumnName("revoked_by");
            e.Property(x => x.RevokedAt).HasColumnName("revoked_at").HasColumnType("timestamptz");
            e.Property(x => x.RevokeReason).HasColumnName("revoke_reason");
            e.Property(x => x.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            e.HasIndex(x => new { x.LegalEntity, x.Grantee, x.Status }).HasDatabaseName("ix_purpose_grant_grantee");
        });

        modelBuilder.Entity<SubjectLinkRow>(e =>
        {
            e.ToTable("subject_link", t => t.HasCheckConstraint("ck_subject_link_kind", "kind IN ('POLICY','INVOICE','CLAIM')"));
            e.HasKey(x => x.LinkId).HasName("pk_subject_link");
            e.Property(x => x.LinkId).HasColumnName("link_id");
            e.Property(x => x.SubjectToken).HasColumnName("subject_token");
            e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.BusinessId).HasColumnName("business_id");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.Property(x => x.RestrictedAt).HasColumnName("restricted_at").HasColumnType("timestamptz");
            e.Property(x => x.AnonymisedAt).HasColumnName("anonymised_at").HasColumnType("timestamptz");
            e.HasIndex(x => new { x.SubjectToken, x.LegalEntity, x.Kind, x.BusinessId }).IsUnique().HasDatabaseName("ux_subject_link");
            e.HasIndex(x => new { x.Kind, x.BusinessId }).HasDatabaseName("ix_subject_link_business");
        });
    }

    private static void MapFact<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e)
        where T : ConformedFactRow
    {
        e.Property(x => x.RowId).HasColumnName("row_id");
        e.Property(x => x.LegalEntity).HasColumnName("legal_entity");
        e.Property(x => x.ProductCode).HasColumnName("product_code");
        e.Property(x => x.ValidFrom).HasColumnName("valid_from").HasColumnType("timestamptz");
        e.Property(x => x.ValidTo).HasColumnName("valid_to").HasColumnType("timestamptz");
        e.Property(x => x.RecordedFrom).HasColumnName("recorded_from").HasColumnType("timestamptz");
        e.Property(x => x.RecordedTo).HasColumnName("recorded_to").HasColumnType("timestamptz");
        e.Property(x => x.SourceEventId).HasColumnName("source_event_id");
        e.HasIndex(x => new { x.LegalEntity, x.ValidFrom }).HasDatabaseName($"ix_{e.Metadata.GetTableName()}_valid");
    }
}

/// <summary>One registered version of a data contract (the payload shape DAT expects of an event type).</summary>
internal sealed class DataContractRow
{
    public Guid ContractId { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Major { get; set; }

    public int Minor { get; set; }

    public string Producer { get; set; } = string.Empty;

    public string Document { get; set; } = "{}";

    public string Compatibility { get; set; } = "{}";

    public Instant CreatedAt { get; set; }
}

/// <summary>An event accepted into the raw layer; <c>event_id</c> is unique so redelivery is a no-op.</summary>
internal sealed class EventLedgerRow
{
    public Guid EventId { get; set; }

    public string RegistryName { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public string Producer { get; set; } = string.Empty;

    public string SchemaVersion { get; set; } = string.Empty;

    public string AggregateType { get; set; } = string.Empty;

    public string AggregateId { get; set; } = string.Empty;

    public long AggregateSequence { get; set; }

    public Instant OccurredAt { get; set; }

    public string LegalEntity { get; set; } = string.Empty;

    public string Origin { get; set; } = string.Empty;

    public string Envelope { get; set; } = "{}";

    public Instant ReceivedAt { get; set; }
}

/// <summary>An event refused by validation, kept with its reasons until released.</summary>
internal sealed class QuarantineRow
{
    public Guid QuarantineId { get; set; }

    public Guid EventId { get; set; }

    public string RegistryName { get; set; } = string.Empty;

    public string Reasons { get; set; } = "[]";

    public string Envelope { get; set; } = "{}";

    public string Status { get; set; } = "QUARANTINED";

    public Instant ReceivedAt { get; set; }

    public Instant? ReleasedAt { get; set; }
}

/// <summary>Per-subject data key (crypto-shred): destroying the key makes the encrypted facts unreadable.</summary>
internal sealed class SubjectKeyRow
{
    public string SubjectToken { get; set; } = string.Empty;

    public Guid KeyId { get; set; }

    public byte[]? KeyMaterial { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant? DestroyedAt { get; set; }

    public Instant? RestrictedAt { get; set; }
}

/// <summary>A fact held about a subject, encrypted under the subject key; blanked on erasure.</summary>
internal sealed class SubjectFactRow
{
    public Guid FactId { get; set; }

    public string SubjectToken { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string FactKey { get; set; } = string.Empty;

    public byte[]? Cipher { get; set; }

    public bool Blanked { get; set; }

    public Instant CreatedAt { get; set; }
}

/// <summary>Erasure idempotency ledger: the stored result is returned on every repeat of a request id.</summary>
internal sealed class ErasureRequestRow
{
    public string RequestId { get; set; } = string.Empty;

    public string SubjectToken { get; set; } = string.Empty;

    public Guid? DsarRef { get; set; }

    public string Result { get; set; } = "{}";

    public Instant ExecutedAt { get; set; }
}

/// <summary>Minimal model registry row.</summary>
internal sealed class ModelRow
{
    public Guid ModelId { get; set; }

    public string FeatureKey { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string Card { get; set; } = "{}";

    public string Status { get; set; } = "ACTIVE";

    public string? SuspendedReason { get; set; }

    public Instant CreatedAt { get; set; }

    public string? CreatedBy { get; set; }

    public string? SubmittedBy { get; set; }

    public string? ValidatedBy { get; set; }

    public string? ValidationOutcome { get; set; }

    public string? ValidationFindings { get; set; }

    public string? ApprovedBy { get; set; }

    public DateOnly? EffectiveDate { get; set; }

    public string? RetiredReason { get; set; }

    public bool DriftFlagged { get; set; }

    public string? DriftReason { get; set; }
}

/// <summary>One lifecycle step of a model (the status timeline).</summary>
internal sealed class ModelTransitionRow
{
    public Guid TransitionId { get; set; }

    public Guid ModelId { get; set; }

    public string Status { get; set; } = string.Empty;

    public string ActorKey { get; set; } = string.Empty;

    public string? Note { get; set; }

    public Instant At { get; set; }
}

/// <summary>One monitored metric record (PSI, drift, accuracy) of a model version.</summary>
internal sealed class ModelMetricRow
{
    public Guid MetricId { get; set; }

    public Guid ModelId { get; set; }

    public string Metric { get; set; } = string.Empty;

    public decimal Value { get; set; }

    public decimal? Threshold { get; set; }

    public bool Breached { get; set; }

    public int SampleSize { get; set; }

    public Instant? WindowFrom { get; set; }

    public Instant? WindowTo { get; set; }

    public Guid? BreachId { get; set; }

    public Instant RecordedAt { get; set; }
}

/// <summary>The outcome of one bias test run.</summary>
internal sealed class BiasReportRow
{
    public Guid BiasReportId { get; set; }

    public Guid? ModelId { get; set; }

    public string FeatureKey { get; set; } = string.Empty;

    public string Metric { get; set; } = string.Empty;

    public string ProxyGroup { get; set; } = string.Empty;

    public decimal Ratio { get; set; }

    public int SampleSize { get; set; }

    public bool Breached { get; set; }

    public Instant CreatedAt { get; set; }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> on this project.</summary>
internal sealed class DataDbContextDesignTimeFactory : IDesignTimeDbContextFactory<DataDbContext>
{
    public DataDbContext CreateDbContext(string[] args) =>
        new(ModuleDbContextRegistration.MigrationOptions<DataDbContext>("Host=localhost;Database=coreins_design;Username=design", DataModule.Schema));
}

/// <summary>Marks a raw event as already conformed (idempotency guard of the projector).</summary>
internal sealed class ProjectedEventRow
{
    public Guid EventId { get; set; }

    public Instant ProjectedAt { get; set; }
}

/// <summary>Shared bitemporal columns of the conformed facts: valid time from the business event, record time from ingestion.</summary>
internal abstract class ConformedFactRow
{
    public Guid RowId { get; set; }

    public string LegalEntity { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    public Instant ValidFrom { get; set; }

    public Instant? ValidTo { get; set; }

    public Instant RecordedFrom { get; set; }

    public Instant? RecordedTo { get; set; }

    public Guid SourceEventId { get; set; }
}

/// <summary>State of one policy term over valid and record time.</summary>
internal sealed class FactPolicyTermRow : ConformedFactRow
{
    public Guid PolicyId { get; set; }

    public Guid TermId { get; set; }

    public string Status { get; set; } = string.Empty;

    public string? Reason { get; set; }

    /// <summary>Coarse postcode area of the risk from the policy event (BO-DAT-08); null when the event carried none.</summary>
    public string? PostcodeArea { get; set; }

    /// <summary>Sum insured of the term (BO-DAT-08); null when unknown.</summary>
    public decimal? SumInsured { get; set; }

    public string? SumInsuredCurrency { get; set; }
}

/// <summary>One premium-ledger amount per invoice and charge category (credit notes are negative).</summary>
internal sealed class FactPremiumRow : ConformedFactRow
{
    public Guid InvoiceId { get; set; }

    public Guid? TermId { get; set; }

    public string Category { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;
}

/// <summary>One claim movement (reserve change, payment, payment void); the natural key makes a restatement a correction.</summary>
internal sealed class FactClaimMovementRow : ConformedFactRow
{
    public Guid ClaimId { get; set; }

    public string MovementKey { get; set; } = string.Empty;

    public string MovementType { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public Guid? PolicyTermId { get; set; }
}

/// <summary>One mart run: the scope (entity, mart, period, as-of instants), the snapshot hash and the figure count (BO-DAT-03). Append-only.</summary>
internal sealed class MartRunRow
{
    public Guid RunId { get; set; }

    public string LegalEntity { get; set; } = string.Empty;

    public string MartCode { get; set; } = string.Empty;

    public string Period { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    public Instant ValidAt { get; set; }

    public Instant KnownAt { get; set; }

    public string Status { get; set; } = string.Empty;

    public string DefinitionVersion { get; set; } = string.Empty;

    public string LegalStatus { get; set; } = string.Empty;

    public string SnapshotHash { get; set; } = string.Empty;

    public string SnapshotKey { get; set; } = string.Empty;

    public int FigureCount { get; set; }

    public long SourceRowCount { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

/// <summary>One figure of a mart run; the key is mart-defined and unique within the run.</summary>
internal sealed class MartFigureRow
{
    public Guid FigureId { get; set; }

    public Guid RunId { get; set; }

    public string FigureKey { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    public string PeriodMonth { get; set; } = string.Empty;

    public string Dimension { get; set; } = string.Empty;

    public string Metric { get; set; } = string.Empty;

    public decimal Value { get; set; }

    public string Unit { get; set; } = string.Empty;

    public long SourceCount { get; set; }
}

/// <summary>A manual adjustment line on one figure of a run (BO-DAT-04). Append-only; the stored figure never changes: adjusted = figure + sum of lines.</summary>
internal sealed class MartAdjustmentRow
{
    public Guid AdjustmentId { get; set; }

    public Guid RunId { get; set; }

    public string FigureKey { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string EvidenceRef { get; set; } = string.Empty;

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

/// <summary>A sign-off of a run, bound to the snapshot hash plus the adjustments hash at signing time (BO-DAT-04). It is valid only while the run's current bound hash equals it.</summary>
internal sealed class MartSignOffRow
{
    public Guid SignOffId { get; set; }

    public Guid RunId { get; set; }

    public string SnapshotHash { get; set; } = string.Empty;

    public string AdjustmentsHash { get; set; } = string.Empty;

    public string BoundHash { get; set; } = string.Empty;

    public string Comment { get; set; } = string.Empty;

    public string SignedBy { get; set; } = string.Empty;

    public Instant SignedAt { get; set; }
}
