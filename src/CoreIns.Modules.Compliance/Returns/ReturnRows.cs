using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.Returns;

/// <summary>Annual return states: DRAFT (generated, findings known), READY (approval requested or granted), SUBMITTED, ACKNOWLEDGED, REJECTED, SUPERSEDED (replaced by an amendment).</summary>
internal static class ReturnStatuses
{
    public const string Draft = "DRAFT";
    public const string Ready = "READY";
    public const string Submitted = "SUBMITTED";
    public const string Acknowledged = "ACKNOWLEDGED";
    public const string Rejected = "REJECTED";
    public const string Superseded = "SUPERSEDED";

    public static bool IsOpen(string status) => status is Draft or Ready;
}

internal static class ReturnApprovalStatuses
{
    public const string None = "NONE";
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
}

internal static class EnfiaStatuses
{
    public const string Imported = "IMPORTED";
    public const string Proposed = "PROPOSED";
    public const string Decided = "DECIDED";
    public const string Transmitted = "TRANSMITTED";
}

/// <summary>An annual return (cmp.annual_return). One active (not SUPERSEDED) row per legal entity, type and reference period.</summary>
internal sealed class AnnualReturnRow
{
    public Guid ReturnId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Number { get; set; } = string.Empty;

    public string ReturnType { get; set; } = string.Empty;

    public string ReferencePeriod { get; set; } = string.Empty;

    public BusinessDate PeriodFrom { get; set; }

    public BusinessDate PeriodTo { get; set; }

    public int Version { get; set; } = 1;

    public Guid? AmendedFromId { get; set; }

    public Guid? SubmissionId { get; set; }

    public string Status { get; set; } = ReturnStatuses.Draft;

    public int RecordCount { get; set; }

    /// <summary>JSON array of name/value control totals.</summary>
    public string ControlTotals { get; set; } = "[]";

    public string FileName { get; set; } = string.Empty;

    public string FileHash { get; set; } = string.Empty;

    /// <summary>JSON array of findings (capped; the counts are exact).</summary>
    public string Findings { get; set; } = "[]";

    public int BlockingCount { get; set; }

    public int WarningCount { get; set; }

    public Instant? ValidatedAt { get; set; }

    public string RulesVersion { get; set; } = string.Empty;

    public string RulesLegalStatus { get; set; } = "Unverified";

    public BusinessDate? DueDate { get; set; }

    public string Participants { get; set; } = "[]";

    public string ApprovalStatus { get; set; } = ReturnApprovalStatuses.None;

    public Guid? ApprovalRequestId { get; set; }

    public string? ContentHash { get; set; }

    public string PreparedBy { get; set; } = string.Empty;

    public string? RequestedBy { get; set; }

    public string? ApprovedBy { get; set; }

    public string? FilingChannel { get; set; }

    public Instant? FiledAt { get; set; }

    public string? Filer { get; set; }

    public string? FilingReference { get; set; }

    public string? ReceiptOutcome { get; set; }

    public string? ReceiptReference { get; set; }

    public string? ReceiptNote { get; set; }

    public Instant? ReceiptAt { get; set; }

    public string? Note { get; set; }

    public Instant CreatedAt { get; set; }

    public int RecordVersion { get; set; }
}

/// <summary>One record of a return (cmp.annual_return_line); the record content is JSON (personal data stays in this table).</summary>
internal sealed class AnnualReturnLineRow
{
    public Guid LineId { get; set; }

    public Guid ReturnId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public int LineNo { get; set; }

    public string PolicyNumber { get; set; } = string.Empty;

    public string Data { get; set; } = "{}";
}

/// <summary>Append-only history line of a return (cmp.annual_return_history).</summary>
internal sealed class AnnualReturnHistoryRow
{
    public Guid HistoryId { get; set; }

    public Guid ReturnId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Kind { get; set; } = "TRANSITION";

    public string? FromStatus { get; set; }

    public string? ToStatus { get; set; }

    public string Actor { get; set; } = string.Empty;

    public Instant At { get; set; }

    public string? Text { get; set; }
}

/// <summary>An ENFIA confirmation (cmp.enfia_confirmation): the authority request, the proposed match, the analyst decision, the transmission.</summary>
internal sealed class EnfiaConfirmationRow
{
    public Guid ConfirmationId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid BatchId { get; set; }

    public int ReferenceYear { get; set; }

    public string TaxpayerAfm { get; set; } = string.Empty;

    public string PropertyId { get; set; } = string.Empty;

    public string? DeclaredPolicyNumber { get; set; }

    public string Status { get; set; } = EnfiaStatuses.Imported;

    /// <summary>NONE, CONFIRM or DECLINE.</summary>
    public string Proposal { get; set; } = "NONE";

    public string? ProposalReason { get; set; }

    public string? MatchedPolicyNumber { get; set; }

    public int? CoverDays { get; set; }

    public int? RequiredCoverDays { get; set; }

    public string? Decision { get; set; }

    public string? DecisionReason { get; set; }

    public string? DecidedBy { get; set; }

    public Instant? DecidedAt { get; set; }

    public string? TransmittedBy { get; set; }

    public Instant? TransmittedAt { get; set; }

    public string? TransmissionChannel { get; set; }

    public string? AcknowledgementReference { get; set; }

    public string RulesLegalStatus { get; set; } = "Unverified";

    public BusinessDate? DueDate { get; set; }

    public Instant CreatedAt { get; set; }

    public int RecordVersion { get; set; }
}

internal static class ReturnMapping
{
    public static void MapReturns(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AnnualReturnRow>(entity =>
        {
            entity.ToTable("annual_return", table =>
            {
                table.HasCheckConstraint("ck_annual_return_status", "status IN ('DRAFT','READY','SUBMITTED','ACKNOWLEDGED','REJECTED','SUPERSEDED')");
                table.HasCheckConstraint("ck_annual_return_approval_status", "approval_status IN ('NONE','PENDING','APPROVED')");
                table.HasCheckConstraint("ck_annual_return_legal_status", "rules_legal_status IN ('Settled','Unverified','PendingOpinion')");
                table.HasCheckConstraint("ck_annual_return_version", "version >= 1 AND record_version >= 1 AND record_count >= 0");
            });
            entity.HasKey(e => e.ReturnId).HasName("pk_annual_return");
            entity.Property(e => e.ReturnId).HasColumnName("return_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Number).HasColumnName("number");
            entity.Property(e => e.ReturnType).HasColumnName("return_type");
            entity.Property(e => e.ReferencePeriod).HasColumnName("reference_period");
            entity.Property(e => e.PeriodFrom).HasColumnName("period_from");
            entity.Property(e => e.PeriodTo).HasColumnName("period_to");
            entity.Property(e => e.Version).HasColumnName("version");
            entity.Property(e => e.AmendedFromId).HasColumnName("amended_from_id");
            entity.Property(e => e.SubmissionId).HasColumnName("submission_id");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.RecordCount).HasColumnName("record_count");
            entity.Property(e => e.ControlTotals).HasColumnName("control_totals").HasColumnType("jsonb");
            entity.Property(e => e.FileName).HasColumnName("file_name");
            entity.Property(e => e.FileHash).HasColumnName("file_hash");
            entity.Property(e => e.Findings).HasColumnName("findings").HasColumnType("jsonb");
            entity.Property(e => e.BlockingCount).HasColumnName("blocking_count");
            entity.Property(e => e.WarningCount).HasColumnName("warning_count");
            entity.Property(e => e.ValidatedAt).HasColumnName("validated_at").HasColumnType("timestamptz");
            entity.Property(e => e.RulesVersion).HasColumnName("rules_version");
            entity.Property(e => e.RulesLegalStatus).HasColumnName("rules_legal_status");
            entity.Property(e => e.DueDate).HasColumnName("due_date");
            entity.Property(e => e.Participants).HasColumnName("participants").HasColumnType("jsonb");
            entity.Property(e => e.ApprovalStatus).HasColumnName("approval_status");
            entity.Property(e => e.ApprovalRequestId).HasColumnName("approval_request_id");
            entity.Property(e => e.ContentHash).HasColumnName("content_hash");
            entity.Property(e => e.PreparedBy).HasColumnName("prepared_by");
            entity.Property(e => e.RequestedBy).HasColumnName("requested_by");
            entity.Property(e => e.ApprovedBy).HasColumnName("approved_by");
            entity.Property(e => e.FilingChannel).HasColumnName("filing_channel");
            entity.Property(e => e.FiledAt).HasColumnName("filed_at").HasColumnType("timestamptz");
            entity.Property(e => e.Filer).HasColumnName("filer");
            entity.Property(e => e.FilingReference).HasColumnName("filing_reference");
            entity.Property(e => e.ReceiptOutcome).HasColumnName("receipt_outcome");
            entity.Property(e => e.ReceiptReference).HasColumnName("receipt_reference");
            entity.Property(e => e.ReceiptNote).HasColumnName("receipt_note");
            entity.Property(e => e.ReceiptAt).HasColumnName("receipt_at").HasColumnType("timestamptz");
            entity.Property(e => e.Note).HasColumnName("note");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => new { e.LegalEntityId, e.Number }).IsUnique().HasDatabaseName("ux_annual_return_number");
            entity.HasIndex(e => new { e.LegalEntityId, e.ReturnType, e.ReferencePeriod }).IsUnique().HasFilter("status <> 'SUPERSEDED'").HasDatabaseName("ux_annual_return_active");
            entity.HasIndex(e => e.AmendedFromId).IsUnique().HasDatabaseName("ux_annual_return_amended_from");
        });

        modelBuilder.Entity<AnnualReturnLineRow>(entity =>
        {
            entity.ToTable("annual_return_line");
            entity.HasKey(e => e.LineId).HasName("pk_annual_return_line");
            entity.Property(e => e.LineId).HasColumnName("line_id");
            entity.Property(e => e.ReturnId).HasColumnName("return_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.LineNo).HasColumnName("line_no");
            entity.Property(e => e.PolicyNumber).HasColumnName("policy_number");
            entity.Property(e => e.Data).HasColumnName("data").HasColumnType("jsonb");
            entity.HasIndex(e => new { e.ReturnId, e.LineNo }).IsUnique().HasDatabaseName("ux_annual_return_line_no");
        });

        modelBuilder.Entity<AnnualReturnHistoryRow>(entity =>
        {
            entity.ToTable("annual_return_history", table => table.HasCheckConstraint("ck_annual_return_history_kind", "kind IN ('TRANSITION','COMMENT')"));
            entity.HasKey(e => e.HistoryId).HasName("pk_annual_return_history");
            entity.Property(e => e.HistoryId).HasColumnName("history_id");
            entity.Property(e => e.ReturnId).HasColumnName("return_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Kind).HasColumnName("kind");
            entity.Property(e => e.FromStatus).HasColumnName("from_status");
            entity.Property(e => e.ToStatus).HasColumnName("to_status");
            entity.Property(e => e.Actor).HasColumnName("actor");
            entity.Property(e => e.At).HasColumnName("at").HasColumnType("timestamptz");
            entity.Property(e => e.Text).HasColumnName("text");
            entity.HasIndex(e => new { e.ReturnId, e.At }).HasDatabaseName("ix_annual_return_history_return");
        });

        modelBuilder.Entity<EnfiaConfirmationRow>(entity =>
        {
            entity.ToTable("enfia_confirmation", table =>
            {
                table.HasCheckConstraint("ck_enfia_status", "status IN ('IMPORTED','PROPOSED','DECIDED','TRANSMITTED')");
                table.HasCheckConstraint("ck_enfia_proposal", "proposal IN ('NONE','CONFIRM','DECLINE')");
                table.HasCheckConstraint("ck_enfia_decision", "decision IS NULL OR decision IN ('CONFIRM','DECLINE')");
                table.HasCheckConstraint("ck_enfia_legal_status", "rules_legal_status IN ('Settled','Unverified','PendingOpinion')");
            });
            entity.HasKey(e => e.ConfirmationId).HasName("pk_enfia_confirmation");
            entity.Property(e => e.ConfirmationId).HasColumnName("confirmation_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.ReferenceYear).HasColumnName("reference_year");
            entity.Property(e => e.TaxpayerAfm).HasColumnName("taxpayer_afm");
            entity.Property(e => e.PropertyId).HasColumnName("property_id");
            entity.Property(e => e.DeclaredPolicyNumber).HasColumnName("declared_policy_number");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Proposal).HasColumnName("proposal");
            entity.Property(e => e.ProposalReason).HasColumnName("proposal_reason");
            entity.Property(e => e.MatchedPolicyNumber).HasColumnName("matched_policy_number");
            entity.Property(e => e.CoverDays).HasColumnName("cover_days");
            entity.Property(e => e.RequiredCoverDays).HasColumnName("required_cover_days");
            entity.Property(e => e.Decision).HasColumnName("decision");
            entity.Property(e => e.DecisionReason).HasColumnName("decision_reason");
            entity.Property(e => e.DecidedBy).HasColumnName("decided_by");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            entity.Property(e => e.TransmittedBy).HasColumnName("transmitted_by");
            entity.Property(e => e.TransmittedAt).HasColumnName("transmitted_at").HasColumnType("timestamptz");
            entity.Property(e => e.TransmissionChannel).HasColumnName("transmission_channel");
            entity.Property(e => e.AcknowledgementReference).HasColumnName("acknowledgement_reference");
            entity.Property(e => e.RulesLegalStatus).HasColumnName("rules_legal_status");
            entity.Property(e => e.DueDate).HasColumnName("due_date");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            entity.HasIndex(e => new { e.LegalEntityId, e.ReferenceYear, e.TaxpayerAfm, e.PropertyId }).IsUnique().HasDatabaseName("ux_enfia_request");
            entity.HasIndex(e => new { e.LegalEntityId, e.BatchId }).HasDatabaseName("ix_enfia_batch");
        });
    }
}
