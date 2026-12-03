using CoreIns.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoreIns.Modules.Rating.Persistence;

/// <summary>
/// The Rating module's EF Core context (schema <c>rat</c>). It defines the tables and their migrations; the module reads
/// and writes them with Dapper on the scope's <see cref="DbSession"/> connection (content-addressed inserts are
/// <c>ON CONFLICT DO NOTHING</c>), so a worksheet commits with the caller's transaction. Internal to the module.
/// </summary>
internal sealed class RatingDbContext(DbContextOptions<RatingDbContext> options) : ModuleDbContext(options)
{
    public DbSet<RateTableVersionRow> RateTableVersions => Set<RateTableVersionRow>();

    public DbSet<RatingArtifactRow> RatingArtifacts => Set<RatingArtifactRow>();

    public DbSet<RateActivationRow> RateActivations => Set<RateActivationRow>();

    public DbSet<RatingChangeSetRow> ChangeSets => Set<RatingChangeSetRow>();

    public DbSet<ArtifactReleaseRow> Releases => Set<ArtifactReleaseRow>();

    public DbSet<GoldenCaseRow> GoldenCases => Set<GoldenCaseRow>();

    public DbSet<GoldenRunRow> GoldenRuns => Set<GoldenRunRow>();

    public DbSet<GoldenRebaselineRow> GoldenRebaselines => Set<GoldenRebaselineRow>();

    public DbSet<RateBatchRow> RateBatches => Set<RateBatchRow>();

    public DbSet<RateBatchItemRow> RateBatchItems => Set<RateBatchItemRow>();

    public DbSet<LegacyRatingRow> LegacyRatings => Set<LegacyRatingRow>();

    public DbSet<WorksheetRow> Worksheets => Set<WorksheetRow>();

    public DbSet<WorksheetIndexRow> WorksheetIndex => Set<WorksheetIndexRow>();

    protected override string Schema => RatingModule.Schema;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<RateTableVersionRow>(entity =>
        {
            entity.ToTable("rate_table_version", table =>
            {
                table.HasCheckConstraint("ck_rate_table_version_hash", "table_hash ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("ck_rate_table_version_status", "data_status IN ('ILLUSTRATIVE_TEST_DATA', 'APPROVED')");
            });
            entity.HasKey(e => e.TableHash).HasName("pk_rate_table_version");
            entity.Property(e => e.TableHash).HasColumnName("table_hash").HasColumnType("char(64)");
            entity.Property(e => e.TableCode).HasColumnName("table_code");
            entity.Property(e => e.VersionNo).HasColumnName("version_no");
            entity.Property(e => e.HitPolicy).HasColumnName("hit_policy");
            entity.Property(e => e.DataStatus).HasColumnName("data_status");
            entity.Property(e => e.Definition).HasColumnName("definition").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.HasIndex(e => new { e.TableCode, e.VersionNo }).HasDatabaseName("ix_rate_table_version_code");
        });

        modelBuilder.Entity<RatingArtifactRow>(entity =>
        {
            entity.ToTable("rating_artifact", table =>
            {
                table.HasCheckConstraint("ck_rating_artifact_hash", "artefact_hash ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("ck_rating_artifact_status", "data_status IN ('ILLUSTRATIVE_TEST_DATA', 'APPROVED')");
            });
            entity.HasKey(e => e.ArtefactHash).HasName("pk_rating_artifact");
            entity.Property(e => e.ArtefactHash).HasColumnName("artefact_hash").HasColumnType("char(64)");
            entity.Property(e => e.ArtefactCode).HasColumnName("artefact_code");
            entity.Property(e => e.Label).HasColumnName("label");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.ProductVersion).HasColumnName("product_version");
            entity.Property(e => e.EngineVersion).HasColumnName("engine_version");
            entity.Property(e => e.DataStatus).HasColumnName("data_status");
            entity.Property(e => e.Definition).HasColumnName("definition").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.HasIndex(e => new { e.ProductCode, e.ProductVersion }).HasDatabaseName("ix_rating_artifact_product");
        });

        modelBuilder.Entity<RateActivationRow>(entity =>
        {
            entity.ToTable("rate_activation", table =>
            {
                table.HasCheckConstraint("ck_rate_activation_status", "status IN ('Scheduled', 'Active', 'Superseded', 'Cancelled', 'RolledBack')");
                table.HasCheckConstraint("ck_rate_activation_range", "effective_to IS NULL OR effective_to > effective_from");
                table.HasCheckConstraint("ck_rate_activation_fallback", "(fallback_source_version IS NULL) = (source_event_id IS NULL)");
            });
            entity.HasKey(e => e.ActivationId).HasName("pk_rate_activation");
            entity.Property(e => e.ActivationId).HasColumnName("activation_id");
            entity.Property(e => e.FallbackSourceVersion).HasColumnName("fallback_source_version");
            entity.Property(e => e.SourceEventId).HasColumnName("source_event_id");
            entity.HasIndex(e => e.SourceEventId).IsUnique().HasDatabaseName("ux_rate_activation_source_event");
            entity.Property(e => e.ArtefactHash).HasColumnName("artefact_hash").HasColumnType("char(64)");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.ProductVersion).HasColumnName("product_version");
            entity.Property(e => e.EffectiveFrom).HasColumnName("effective_from");
            entity.Property(e => e.EffectiveTo).HasColumnName("effective_to");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.HasIndex(e => new { e.ProductCode, e.ProductVersion, e.EffectiveFrom }).IsUnique().HasDatabaseName("ux_rate_activation_product_from");
            entity.HasOne<RatingArtifactRow>().WithMany().HasForeignKey(e => e.ArtefactHash)
                .HasConstraintName("fk_rate_activation_artifact").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RatingChangeSetRow>(entity =>
        {
            entity.ToTable("change_set", table => table.HasCheckConstraint("ck_change_set_status", "status IN ('OPEN', 'BUILT')"));
            entity.HasKey(e => e.ChangeSetId).HasName("pk_change_set");
            entity.Property(e => e.ChangeSetId).HasColumnName("change_set_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasColumnType("char(2)");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.ProductVersion).HasColumnName("product_version");
            entity.Property(e => e.BaseArtefactHash).HasColumnName("base_artefact_hash").HasColumnType("char(64)");
            entity.Property(e => e.Tables).HasColumnName("tables").HasColumnType("jsonb");
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedBy).HasColumnName("updated_by");
            entity.HasIndex(e => new { e.ProductCode, e.ProductVersion }).HasDatabaseName("ix_change_set_product");
        });

        modelBuilder.Entity<ArtifactReleaseRow>(entity =>
        {
            entity.ToTable("artifact_release", table =>
                table.HasCheckConstraint("ck_artifact_release_status", "status IN ('BUILT', 'SUBMITTED', 'APPROVED', 'RETURNED', 'SCHEDULED', 'ROLLED_BACK')"));
            entity.HasKey(e => e.ReleaseId).HasName("pk_artifact_release");
            entity.Property(e => e.ReleaseId).HasColumnName("release_id");
            entity.Property(e => e.ChangeSetId).HasColumnName("change_set_id");
            entity.Property(e => e.ArtefactHash).HasColumnName("artefact_hash").HasColumnType("char(64)");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasColumnType("char(2)");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.ProductVersion).HasColumnName("product_version");
            entity.Property(e => e.DataStatus).HasColumnName("data_status");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.PayloadHash).HasColumnName("payload_hash").HasColumnType("char(64)");
            entity.Property(e => e.ApprovalRequestId).HasColumnName("approval_request_id");
            entity.Property(e => e.BuiltBy).HasColumnName("built_by");
            entity.Property(e => e.BuiltAt).HasColumnName("built_at").HasColumnType("timestamptz");
            entity.Property(e => e.SubmittedBy).HasColumnName("submitted_by");
            entity.Property(e => e.SubmittedByPrincipal).HasColumnName("submitted_by_principal");
            entity.Property(e => e.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecidedBy).HasColumnName("decided_by");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecisionComment).HasColumnName("decision_comment");
            entity.Property(e => e.ActivationId).HasColumnName("activation_id");
            entity.Property(e => e.EffectiveFrom).HasColumnName("effective_from");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version");
            entity.HasIndex(e => e.ArtefactHash).IsUnique().HasDatabaseName("ux_artifact_release_artifact");
            entity.HasOne<RatingArtifactRow>().WithMany().HasForeignKey(e => e.ArtefactHash)
                .HasConstraintName("fk_artifact_release_artifact").OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RatingChangeSetRow>().WithMany().HasForeignKey(e => e.ChangeSetId)
                .HasConstraintName("fk_artifact_release_change_set").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GoldenCaseRow>(entity =>
        {
            entity.ToTable("golden_case", table => table.HasCheckConstraint("ck_golden_case_premium", "expected_premium >= 0"));
            entity.HasKey(e => e.CaseId).HasName("pk_golden_case");
            entity.Property(e => e.CaseId).HasColumnName("case_id");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.Suite).HasColumnName("suite");
            entity.Property(e => e.CaseCode).HasColumnName("case_code");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.RiskInput).HasColumnName("risk_input").HasColumnType("jsonb");
            entity.Property(e => e.Coverage).HasColumnName("coverage");
            entity.Property(e => e.BasisDate).HasColumnName("basis_date");
            entity.Property(e => e.ExpectedPremium).HasColumnName("expected_premium").HasColumnType("numeric(18,2)");
            entity.Property(e => e.BaselineVersion).HasColumnName("baseline_version");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedBy).HasColumnName("updated_by");
            entity.HasIndex(e => new { e.Suite, e.CaseCode }).IsUnique().HasDatabaseName("ux_golden_case_suite_code");
            entity.HasIndex(e => e.ProductCode).HasDatabaseName("ix_golden_case_product");
        });

        modelBuilder.Entity<GoldenRunRow>(entity =>
        {
            entity.ToTable("golden_run", table => table.HasCheckConstraint("ck_golden_run_outcome", "outcome IN ('PASSED', 'FAILED')"));
            entity.HasKey(e => e.RunId).HasName("pk_golden_run");
            entity.Property(e => e.RunId).HasColumnName("run_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ArtefactHash).HasColumnName("artefact_hash").HasColumnType("char(64)");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.Results).HasColumnName("results").HasColumnType("jsonb");
            entity.Property(e => e.RunAt).HasColumnName("run_at").HasColumnType("timestamptz");
            entity.Property(e => e.RunBy).HasColumnName("run_by");
            entity.HasIndex(e => e.ArtefactHash).HasDatabaseName("ix_golden_run_artifact");
            entity.HasOne<RatingArtifactRow>().WithMany().HasForeignKey(e => e.ArtefactHash)
                .HasConstraintName("fk_golden_run_artifact").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GoldenRebaselineRow>(entity =>
        {
            entity.ToTable("golden_rebaseline", table => table.HasCheckConstraint("ck_golden_rebaseline_status", "status IN ('PENDING', 'APPLIED', 'REJECTED')"));
            entity.HasKey(e => e.RebaselineId).HasName("pk_golden_rebaseline");
            entity.Property(e => e.RebaselineId).HasColumnName("rebaseline_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.RunId).HasColumnName("run_id");
            entity.Property(e => e.ArtefactHash).HasColumnName("artefact_hash").HasColumnType("char(64)");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.Proposals).HasColumnName("proposals").HasColumnType("jsonb");
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.PayloadHash).HasColumnName("payload_hash").HasColumnType("char(64)");
            entity.Property(e => e.ApprovalRequestId).HasColumnName("approval_request_id");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.RequestedAt).HasColumnName("requested_at").HasColumnType("timestamptz");
            entity.Property(e => e.RequestedBy).HasColumnName("requested_by");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.ProductCode, e.Status }).HasDatabaseName("ix_golden_rebaseline_product_status");
            entity.HasOne<GoldenRunRow>().WithMany().HasForeignKey(e => e.RunId)
                .HasConstraintName("fk_golden_rebaseline_run").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RateBatchRow>(entity =>
        {
            entity.ToTable("rate_batch", table =>
            {
                table.HasCheckConstraint("ck_rate_batch_status", "status IN ('QUEUED', 'RUNNING', 'COMPLETED', 'COMPLETED_WITH_ERRORS', 'CANCELLED')");
                table.HasCheckConstraint("ck_rate_batch_priority", "priority_class IN ('HIGH', 'NORMAL', 'LOW')");
                table.HasCheckConstraint("ck_rate_batch_origin", "origin IN ('LIVE', 'MIGRATION')");
            });
            entity.HasKey(e => e.BatchId).HasName("pk_rate_batch");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.PriorityClass).HasColumnName("priority_class");
            entity.Property(e => e.Origin).HasColumnName("origin");
            entity.Property(e => e.ItemCount).HasColumnName("item_count");
            entity.Property(e => e.LeaseUntil).HasColumnName("lease_until").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.FinishedAt).HasColumnName("finished_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.Status }).HasDatabaseName("ix_rate_batch_entity_status");
        });

        modelBuilder.Entity<RateBatchItemRow>(entity =>
        {
            entity.ToTable("rate_batch_item", table =>
                table.HasCheckConstraint("ck_rate_batch_item_outcome", "outcome IN ('PENDING', 'RATED', 'FAILED', 'CANCELLED')"));
            entity.HasKey(e => new { e.BatchId, e.Seq }).HasName("pk_rate_batch_item");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.Seq).HasColumnName("seq");
            entity.Property(e => e.ItemKey).HasColumnName("item_key");
            entity.Property(e => e.Request).HasColumnName("request").HasColumnType("jsonb");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.WorksheetId).HasColumnName("worksheet_id").HasColumnType("char(64)");
            entity.Property(e => e.CoveragePremiumTotal).HasColumnName("coverage_premium_total").HasColumnType("numeric(18,2)");
            entity.Property(e => e.TaxTotal).HasColumnName("tax_total").HasColumnType("numeric(18,2)");
            entity.Property(e => e.GrossTotal).HasColumnName("gross_total").HasColumnType("numeric(18,2)");
            entity.Property(e => e.Currency).HasColumnName("currency").HasColumnType("char(3)");
            entity.Property(e => e.ErrorCode).HasColumnName("error_code");
            entity.Property(e => e.ErrorMessage).HasColumnName("error_message");
            entity.Property(e => e.RatedAt).HasColumnName("rated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.BatchId, e.ItemKey }).IsUnique().HasDatabaseName("ux_rate_batch_item_key");
            entity.HasIndex(e => new { e.BatchId, e.Outcome }).HasDatabaseName("ix_rate_batch_item_outcome");
            entity.HasOne<RateBatchRow>().WithMany().HasForeignKey(e => e.BatchId)
                .HasConstraintName("fk_rate_batch_item_batch").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LegacyRatingRow>(entity =>
        {
            entity.ToTable("legacy_rating", table =>
            {
                table.HasCheckConstraint("ck_legacy_rating_origin", "origin = 'MIGRATION'");
                table.HasCheckConstraint("ck_legacy_rating_premium", "legacy_premium >= 0");
            });
            entity.HasKey(e => e.LegacyRatingId).HasName("pk_legacy_rating");
            entity.Property(e => e.LegacyRatingId).HasColumnName("legacy_rating_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.SourceKey).HasColumnName("source_key");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.ProductCode).HasColumnName("product_code");
            entity.Property(e => e.Currency).HasColumnName("currency").HasColumnType("char(3)");
            entity.Property(e => e.RatedOn).HasColumnName("rated_on").HasColumnType("date");
            entity.Property(e => e.LegacyPremium).HasColumnName("legacy_premium").HasColumnType("numeric(18,2)");
            entity.Property(e => e.LegacyTaxTotal).HasColumnName("legacy_tax_total").HasColumnType("numeric(18,2)");
            entity.Property(e => e.Coverages).HasColumnName("coverages").HasColumnType("jsonb");
            entity.Property(e => e.Factors).HasColumnName("factors").HasColumnType("jsonb");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.Origin).HasColumnName("origin");
            entity.Property(e => e.ImportedAt).HasColumnName("imported_at").HasColumnType("timestamptz");
            entity.Property(e => e.ImportedBy).HasColumnName("imported_by");
            entity.HasIndex(e => new { e.LegalEntityId, e.SourceKey }).IsUnique().HasDatabaseName("ux_legacy_rating_source");
            entity.HasIndex(e => e.PolicyId).HasDatabaseName("ix_legacy_rating_policy");
            entity.HasIndex(e => e.BatchId).HasDatabaseName("ix_legacy_rating_batch");
        });

        modelBuilder.Entity<WorksheetRow>(entity =>
        {
            entity.ToTable("worksheet", table =>
            {
                table.HasCheckConstraint("ck_worksheet_id", "worksheet_id ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("ck_worksheet_status", "data_status IN ('ILLUSTRATIVE_TEST_DATA', 'APPROVED')");
            });
            entity.HasKey(e => e.WorksheetId).HasName("pk_worksheet");
            entity.Property(e => e.WorksheetId).HasColumnName("worksheet_id").HasColumnType("char(64)");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasColumnType("char(2)");
            entity.Property(e => e.ArtefactHash).HasColumnName("artefact_hash").HasColumnType("char(64)");
            entity.Property(e => e.ConfigurationHash).HasColumnName("configuration_hash").HasColumnType("char(64)");
            entity.Property(e => e.InputHash).HasColumnName("input_hash").HasColumnType("char(64)");
            entity.Property(e => e.EngineVersion).HasColumnName("engine_version");
            entity.Property(e => e.DataStatus).HasColumnName("data_status");
            entity.Property(e => e.Body).HasColumnName("body").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.HasIndex(e => e.ArtefactHash).HasDatabaseName("ix_worksheet_artifact");
            entity.HasOne<RatingArtifactRow>().WithMany().HasForeignKey(e => e.ArtefactHash)
                .HasConstraintName("fk_worksheet_artifact").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WorksheetIndexRow>(entity =>
        {
            entity.ToTable("worksheet_index", table =>
                table.HasCheckConstraint("ck_worksheet_index_retention", "retention_state IN ('QUOTE', 'ATTACHED', 'DRY_RUN')"));
            entity.HasKey(e => e.IndexId).HasName("pk_worksheet_index");
            entity.Property(e => e.IndexId).HasColumnName("index_id").UseIdentityAlwaysColumn();
            entity.Property(e => e.WorksheetId).HasColumnName("worksheet_id").HasColumnType("char(64)");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.QuoteId).HasColumnName("quote_id");
            entity.Property(e => e.JobId).HasColumnName("job_id");
            entity.Property(e => e.TransactionId).HasColumnName("transaction_id");
            entity.Property(e => e.Mode).HasColumnName("mode");
            entity.Property(e => e.RetentionState).HasColumnName("retention_state");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.HasIndex(e => e.WorksheetId).HasDatabaseName("ix_worksheet_index_worksheet");
            entity.HasIndex(e => e.QuoteId).HasDatabaseName("ix_worksheet_index_quote");
            entity.HasOne<WorksheetRow>().WithMany().HasForeignKey(e => e.WorksheetId)
                .HasConstraintName("fk_worksheet_index_worksheet").OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add … --project src/CoreIns.Modules.Rating</c> (no connection opened).</summary>
internal sealed class RatingDbContextDesignTimeFactory : IDesignTimeDbContextFactory<RatingDbContext>
{
    public RatingDbContext CreateDbContext(string[] args) =>
        new(ModuleDbContextRegistration.MigrationOptions<RatingDbContext>("Host=localhost;Database=coreins_design;Username=design", RatingModule.Schema));
}
