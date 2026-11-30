using CoreIns.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Persistence;

/// <summary><c>fin.actuarial_extract</c>: one policy and claim extract of the ledger up to a valuation date (BO-FIN-14b). Append-only; the same ledger state returns the same row again.</summary>
internal sealed class ActuarialExtractRow
{
    public Guid ExtractId { get; set; }

    public Guid LegalEntityId { get; set; }

    public DateOnly ValuationDate { get; set; }

    public int SequenceNo { get; set; }

    public string Currency { get; set; } = string.Empty;

    public decimal LrcBalance { get; set; }

    public decimal LicBalance { get; set; }

    public int PolicyRowCount { get; set; }

    public int ClaimRowCount { get; set; }

    public decimal PolicyNet { get; set; }

    public decimal ClaimNet { get; set; }

    public string PolicyFileName { get; set; } = string.Empty;

    public string PolicySha256 { get; set; } = string.Empty;

    public string PolicyContent { get; set; } = string.Empty;

    public string ClaimFileName { get; set; } = string.Empty;

    public string ClaimSha256 { get; set; } = string.Empty;

    public string ClaimContent { get; set; } = string.Empty;

    /// <summary>Hash over both files: two extracts of the same ledger state carry the same one.</summary>
    public string ContentHash { get; set; } = string.Empty;

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

/// <summary>
/// <c>fin.actuarial_result_set</c>: one result set of an actuarial valuation run (BO-FIN-14b). INVALID (findings with errors) or VALIDATED (a maker-checker approval is open) at
/// submit, then POSTED (the IBNR and LIC adjustments posted, once per run) or REJECTED. A final row never changes.
/// </summary>
internal sealed class ActuarialResultSetRow
{
    public Guid ResultSetId { get; set; }

    public Guid LegalEntityId { get; set; }

    public Guid RunId { get; set; }

    public DateOnly ValuationDate { get; set; }

    public string PeriodCode { get; set; } = string.Empty;

    public string Book { get; set; } = string.Empty;

    public Guid? ExtractId { get; set; }

    public string Status { get; set; } = string.Empty;

    public decimal IbnrTotal { get; set; }

    public decimal LicAdjustmentTotal { get; set; }

    public decimal LrcBalance { get; set; }

    public decimal LicBalance { get; set; }

    /// <summary>The findings of the validation at submit, as JSON.</summary>
    public string Findings { get; set; } = "[]";

    public string ContentHash { get; set; } = string.Empty;

    public string SubmittedBy { get; set; } = string.Empty;

    public Instant SubmittedAt { get; set; }

    public Guid? ApprovalRequestId { get; set; }

    public string? DecidedBy { get; set; }

    public Instant? DecidedAt { get; set; }

    public string? DecisionReason { get; set; }

    public Guid[] PostedJournalIds { get; set; } = [];

    public int RecordVersion { get; set; }
}

/// <summary><c>fin.actuarial_result_line</c>: one adjustment line of a result set; append-only.</summary>
internal sealed class ActuarialResultLineRow
{
    public Guid ResultSetId { get; set; }

    public int LineNo { get; set; }

    public string Measure { get; set; } = string.Empty;

    public string? GroupCode { get; set; }

    public decimal Amount { get; set; }
}

internal static class ActuarialModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ActuarialExtractRow>(e =>
        {
            e.ToTable("actuarial_extract", t => t.HasCheckConstraint("ck_actuarial_extract_hash", "content_hash ~ '^[0-9a-f]{64}$'"));
            e.HasKey(r => r.ExtractId).HasName("pk_actuarial_extract");
            e.Property(r => r.ExtractId).HasColumnName("extract_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.ValuationDate).HasColumnName("valuation_date").HasColumnType("date");
            e.Property(r => r.SequenceNo).HasColumnName("sequence_no");
            e.Property(r => r.Currency).HasColumnName("currency").HasColumnType("char(3)");
            e.Property(r => r.LrcBalance).HasColumnName("lrc_balance").HasColumnType("numeric(19,2)");
            e.Property(r => r.LicBalance).HasColumnName("lic_balance").HasColumnType("numeric(19,2)");
            e.Property(r => r.PolicyRowCount).HasColumnName("policy_row_count");
            e.Property(r => r.ClaimRowCount).HasColumnName("claim_row_count");
            e.Property(r => r.PolicyNet).HasColumnName("policy_net").HasColumnType("numeric(19,2)");
            e.Property(r => r.ClaimNet).HasColumnName("claim_net").HasColumnType("numeric(19,2)");
            e.Property(r => r.PolicyFileName).HasColumnName("policy_file_name");
            e.Property(r => r.PolicySha256).HasColumnName("policy_sha256").HasColumnType("char(64)");
            e.Property(r => r.PolicyContent).HasColumnName("policy_content");
            e.Property(r => r.ClaimFileName).HasColumnName("claim_file_name");
            e.Property(r => r.ClaimSha256).HasColumnName("claim_sha256").HasColumnType("char(64)");
            e.Property(r => r.ClaimContent).HasColumnName("claim_content");
            e.Property(r => r.ContentHash).HasColumnName("content_hash").HasColumnType("char(64)");
            e.Property(r => r.CreatedBy).HasColumnName("created_by");
            e.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.ValuationDate, r.SequenceNo }).IsUnique().HasDatabaseName("ux_actuarial_extract_sequence");
        });

        model.Entity<ActuarialResultSetRow>(e =>
        {
            e.ToTable("actuarial_result_set", t =>
            {
                t.HasCheckConstraint("ck_actuarial_result_set_status", "status IN ('INVALID','VALIDATED','POSTED','REJECTED')");
                t.HasCheckConstraint("ck_actuarial_result_set_period", "period_code ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                t.HasCheckConstraint("ck_actuarial_result_set_hash", "content_hash ~ '^[0-9a-f]{64}$'");
            });
            e.HasKey(r => r.ResultSetId).HasName("pk_actuarial_result_set");
            e.Property(r => r.ResultSetId).HasColumnName("result_set_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.RunId).HasColumnName("run_id");
            e.Property(r => r.ValuationDate).HasColumnName("valuation_date").HasColumnType("date");
            e.Property(r => r.PeriodCode).HasColumnName("period_code");
            e.Property(r => r.Book).HasColumnName("book");
            e.Property(r => r.ExtractId).HasColumnName("extract_id");
            e.Property(r => r.Status).HasColumnName("status");
            e.Property(r => r.IbnrTotal).HasColumnName("ibnr_total").HasColumnType("numeric(19,2)");
            e.Property(r => r.LicAdjustmentTotal).HasColumnName("lic_adjustment_total").HasColumnType("numeric(19,2)");
            e.Property(r => r.LrcBalance).HasColumnName("lrc_balance").HasColumnType("numeric(19,2)");
            e.Property(r => r.LicBalance).HasColumnName("lic_balance").HasColumnType("numeric(19,2)");
            e.Property(r => r.Findings).HasColumnName("findings").HasColumnType("jsonb");
            e.Property(r => r.ContentHash).HasColumnName("content_hash").HasColumnType("char(64)");
            e.Property(r => r.SubmittedBy).HasColumnName("submitted_by");
            e.Property(r => r.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
            e.Property(r => r.ApprovalRequestId).HasColumnName("approval_request_id");
            e.Property(r => r.DecidedBy).HasColumnName("decided_by");
            e.Property(r => r.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            e.Property(r => r.DecisionReason).HasColumnName("decision_reason");
            e.Property(r => r.PostedJournalIds).HasColumnName("posted_journal_ids");
            e.Property(r => r.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            e.HasIndex(r => new { r.LegalEntityId, r.RunId }).HasDatabaseName("ix_actuarial_result_set_run");
            e.HasIndex(r => new { r.LegalEntityId, r.RunId }).IsUnique().HasFilter("status = 'POSTED'").HasDatabaseName("ux_actuarial_result_set_posted_run");
        });

        model.Entity<ActuarialResultLineRow>(e =>
        {
            e.ToTable("actuarial_result_line", t => t.HasCheckConstraint("ck_actuarial_result_line_measure", "measure IN ('IBNR','LIC_ADJUSTMENT')"));
            e.HasKey(r => new { r.ResultSetId, r.LineNo }).HasName("pk_actuarial_result_line");
            e.Property(r => r.ResultSetId).HasColumnName("result_set_id");
            e.Property(r => r.LineNo).HasColumnName("line_no");
            e.Property(r => r.Measure).HasColumnName("measure");
            e.Property(r => r.GroupCode).HasColumnName("group_code");
            e.Property(r => r.Amount).HasColumnName("amount").HasColumnType("numeric(19,2)");
            e.HasOne<ActuarialResultSetRow>().WithMany().HasForeignKey(r => r.ResultSetId).HasConstraintName("fk_actuarial_result_line_set").OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>The accounts, rule code and database guards of the actuarial result posting (BO-FIN-14b).</summary>
internal static class ActuarialAccounts
{
    /// <summary>IBNR provision (liability, credit normal).</summary>
    public const string Ibnr = "GL-2220";

    /// <summary>Actuarial adjustment of the LIC (liability, credit normal).</summary>
    public const string LicAdjustment = "GL-2215";

    /// <summary>Incurred claims: actuarial adjustment (expense, debit normal).</summary>
    public const string Expense = "GL-5130";

    public const string RuleCode = "ACT-ADJ";

    public const string SourceEventType = "ActuarialResultSet";

    /// <summary>Adds the three PLACEHOLDER accounts (not in PRD-09 7.1.4; OI-FIN-11 open) to every chart (entity and book) that exists; written by the actuarial posting only.</summary>
    public const string AddAccounts =
        """
        INSERT INTO fin.gl_account (legal_entity_code, book, account_code, name_el, name_en, account_type, normal_balance, code_origin, system_only, status, source)
        SELECT c.legal_entity_code, c.book, a.code, a.name_el, a.name_en, a.account_type, a.normal_balance, 'TECHNICAL_PLACEHOLDER', true, 'ACTIVE',
               'BO-FIN-14b: actuarial IBNR and LIC adjustments; not in PRD-09 7.1.4'
          FROM (SELECT DISTINCT legal_entity_code, book FROM fin.gl_account) c
         CROSS JOIN (VALUES
            ('GL-2220', 'ΥΠΑ – επιπλέον πρόβλεψη IBNR (τεχνικός κωδικός)', 'LIC – IBNR provision (PLACEHOLDER)', 'LIABILITY', 'CREDIT'),
            ('GL-2215', 'ΥΠΑ – αναλογιστική προσαρμογή (τεχνικός κωδικός)', 'LIC – actuarial adjustment (PLACEHOLDER)', 'LIABILITY', 'CREDIT'),
            ('GL-5130', 'Αποζημιώσεις – αναλογιστική προσαρμογή (τεχνικός κωδικός)', 'Incurred claims – actuarial adjustment (PLACEHOLDER)', 'EXPENSE', 'DEBIT')
         ) AS a(code, name_el, name_en, account_type, normal_balance)
        ON CONFLICT DO NOTHING;
        """;

    public const string RemoveAccounts =
        "DELETE FROM fin.gl_account WHERE account_code IN ('GL-2220', 'GL-2215', 'GL-5130') AND code_origin = 'TECHNICAL_PLACEHOLDER' AND source LIKE 'BO-FIN-14b:%' "
        + "AND NOT EXISTS (SELECT 1 FROM fin.journal_line l WHERE l.account_code IN ('GL-2220', 'GL-2215', 'GL-5130'));";

    public const string Triggers =
        """
        CREATE FUNCTION fin.actuarial_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'fin.%: extracts and result lines are append-only', TG_TABLE_NAME USING ERRCODE = '55000';
        END $$;

        CREATE TRIGGER trg_actuarial_extract_append_only BEFORE UPDATE OR DELETE ON fin.actuarial_extract FOR EACH ROW EXECUTE FUNCTION fin.actuarial_append_only();
        CREATE TRIGGER trg_actuarial_result_line_append_only BEFORE UPDATE OR DELETE ON fin.actuarial_result_line FOR EACH ROW EXECUTE FUNCTION fin.actuarial_append_only();

        CREATE FUNCTION fin.guard_actuarial_result_set() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP = 'DELETE' THEN
                RAISE EXCEPTION 'fin.actuarial_result_set: a result set is never deleted' USING ERRCODE = '55000';
            END IF;
            IF OLD.status IN ('POSTED', 'REJECTED') THEN
                RAISE EXCEPTION 'fin.actuarial_result_set: a % result set is final', OLD.status USING ERRCODE = '55000';
            END IF;
            IF NEW.result_set_id <> OLD.result_set_id OR NEW.legal_entity_id <> OLD.legal_entity_id OR NEW.run_id <> OLD.run_id OR NEW.valuation_date <> OLD.valuation_date
               OR NEW.book <> OLD.book OR NEW.ibnr_total <> OLD.ibnr_total OR NEW.lic_adjustment_total <> OLD.lic_adjustment_total OR NEW.content_hash <> OLD.content_hash
               OR NEW.submitted_by <> OLD.submitted_by THEN
                RAISE EXCEPTION 'fin.actuarial_result_set: identity, content and maker are immutable' USING ERRCODE = '55000';
            END IF;
            IF NOT ((OLD.status = 'INVALID' AND NEW.status = 'REJECTED') OR (OLD.status = 'VALIDATED' AND NEW.status IN ('POSTED', 'REJECTED'))) THEN
                RAISE EXCEPTION 'fin.actuarial_result_set: % to % is not a transition', OLD.status, NEW.status USING ERRCODE = '55000';
            END IF;
            RETURN NEW;
        END $$;

        CREATE TRIGGER trg_actuarial_result_set_guard BEFORE UPDATE OR DELETE ON fin.actuarial_result_set FOR EACH ROW EXECUTE FUNCTION fin.guard_actuarial_result_set();
        """;

    public const string DropTriggers =
        """
        DROP TRIGGER IF EXISTS trg_actuarial_extract_append_only ON fin.actuarial_extract;
        DROP TRIGGER IF EXISTS trg_actuarial_result_line_append_only ON fin.actuarial_result_line;
        DROP TRIGGER IF EXISTS trg_actuarial_result_set_guard ON fin.actuarial_result_set;
        DROP FUNCTION IF EXISTS fin.actuarial_append_only();
        DROP FUNCTION IF EXISTS fin.guard_actuarial_result_set();
        """;
}
