using CoreIns.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Persistence;

/// <summary><c>fin.ifrs17_group</c>: one IFRS 17 group (portfolio, cohort, profitability group, model). Created at first assignment; the code is unique per legal entity.</summary>
internal sealed class Ifrs17GroupRow
{
    public Guid GroupId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string GroupCode { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public string Portfolio { get; set; } = string.Empty;

    public string Cohort { get; set; } = string.Empty;

    public string ProfitabilityGroup { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public bool PaaEligible { get; set; }

    public string LegalStatus { get; set; } = string.Empty;

    public BusinessDate? CoverageStart { get; set; }

    public BusinessDate? CoverageEnd { get; set; }

    public Instant CreatedAt { get; set; }
}

/// <summary>
/// <c>fin.ifrs17_assignment</c>: one immutable version of the assignment of a term (or RI contract) to a group. A correction appends a REVERSAL of the
/// current version and a new ASSIGNMENT; the highest version is current, and it is in force only when it is an ASSIGNMENT.
/// </summary>
internal sealed class Ifrs17AssignmentRow
{
    public Guid AssignmentId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string SubjectKind { get; set; } = string.Empty;

    public Guid SubjectId { get; set; }

    public int Version { get; set; }

    public string EntryKind { get; set; } = string.Empty;

    public Guid GroupId { get; set; }

    public BusinessDate RecognitionDate { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public string DecisionTableVersion { get; set; } = string.Empty;

    public string? CorrectionReason { get; set; }

    public string? CorrectionEvidence { get; set; }

    public string? RecordedBy { get; set; }

    /// <summary>The migration batch that imported it (fin.Import.ifrs17Groups), when it was imported.</summary>
    public Guid? ImportBatchId { get; set; }

    public Instant RecordedAt { get; set; }
}

internal static class Ifrs17Model
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<Ifrs17GroupRow>(e =>
        {
            e.ToTable("ifrs17_group", t =>
            {
                t.HasCheckConstraint("ck_ifrs17_group_kind", "kind IN ('ISSUED','REINSURANCE_HELD')");
                t.HasCheckConstraint("ck_ifrs17_group_profitability", "profitability_group IN ('ONEROUS','NO_SIGNIFICANT_POSSIBILITY','REMAINING')");
                t.HasCheckConstraint("ck_ifrs17_group_model", "model IN ('PAA','GMM_REQUIRED')");
                t.HasCheckConstraint("ck_ifrs17_group_state", "state IN ('OPEN','CLOSED_TO_NEW_CONTRACTS','RUN_OFF','DERECOGNISED')");
                t.HasCheckConstraint("ck_ifrs17_group_currency", "currency ~ '^[A-Z]{3}$'");
            });
            e.HasKey(r => r.GroupId).HasName("pk_ifrs17_group");
            e.Property(r => r.GroupId).HasColumnName("group_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.GroupCode).HasColumnName("group_code");
            e.Property(r => r.Kind).HasColumnName("kind");
            e.Property(r => r.Portfolio).HasColumnName("portfolio");
            e.Property(r => r.Cohort).HasColumnName("cohort");
            e.Property(r => r.ProfitabilityGroup).HasColumnName("profitability_group");
            e.Property(r => r.Model).HasColumnName("model");
            e.Property(r => r.State).HasColumnName("state");
            e.Property(r => r.Currency).HasColumnName("currency").HasColumnType("char(3)");
            e.Property(r => r.PaaEligible).HasColumnName("paa_eligible");
            e.Property(r => r.LegalStatus).HasColumnName("legal_status");
            e.Property(r => r.CoverageStart).HasColumnName("coverage_start");
            e.Property(r => r.CoverageEnd).HasColumnName("coverage_end");
            e.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.GroupCode }).IsUnique().HasDatabaseName("ux_ifrs17_group_code");
        });

        model.Entity<Ifrs17AssignmentRow>(e =>
        {
            e.ToTable("ifrs17_assignment", t =>
            {
                t.HasCheckConstraint("ck_ifrs17_assignment_subject", "subject_kind IN ('TERM','RI_CONTRACT')");
                t.HasCheckConstraint("ck_ifrs17_assignment_entry", "entry_kind IN ('ASSIGNMENT','REVERSAL')");
                t.HasCheckConstraint("ck_ifrs17_assignment_version", "version >= 1");
            });
            e.HasKey(r => r.AssignmentId).HasName("pk_ifrs17_assignment");
            e.Property(r => r.AssignmentId).HasColumnName("assignment_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.SubjectKind).HasColumnName("subject_kind");
            e.Property(r => r.SubjectId).HasColumnName("subject_id");
            e.Property(r => r.Version).HasColumnName("version");
            e.Property(r => r.EntryKind).HasColumnName("entry_kind");
            e.Property(r => r.GroupId).HasColumnName("group_id");
            e.Property(r => r.RecognitionDate).HasColumnName("recognition_date");
            e.Property(r => r.RuleId).HasColumnName("rule_id");
            e.Property(r => r.DecisionTableVersion).HasColumnName("decision_table_version");
            e.Property(r => r.CorrectionReason).HasColumnName("correction_reason");
            e.Property(r => r.CorrectionEvidence).HasColumnName("correction_evidence");
            e.Property(r => r.RecordedBy).HasColumnName("recorded_by");
            e.Property(r => r.ImportBatchId).HasColumnName("import_batch_id");
            e.Property(r => r.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.SubjectKind, r.SubjectId, r.Version }).IsUnique().HasDatabaseName("ux_ifrs17_assignment_version");
            e.HasIndex(r => r.GroupId).HasDatabaseName("ix_ifrs17_assignment_group");
            e.HasIndex(r => r.ImportBatchId).HasDatabaseName("ix_ifrs17_assignment_batch");
            e.HasOne<Ifrs17GroupRow>().WithMany().HasForeignKey(r => r.GroupId).HasConstraintName("fk_ifrs17_assignment_group").OnDelete(DeleteBehavior.Restrict);
        });
    }
}
