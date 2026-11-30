using CoreIns.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Persistence;

/// <summary><c>fin.fx_rate</c>: one stored FX rate (BO-FIN-12): units of the quote currency per one unit of the base currency on a date. Append-only; a correction is a rate of a later date.</summary>
internal sealed class FxRateRow
{
    public Guid RateId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string BaseCurrency { get; set; } = string.Empty;

    public string QuoteCurrency { get; set; } = string.Empty;

    public DateOnly RateDate { get; set; }

    public decimal Rate { get; set; }

    public string RateType { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public string LegalStatus { get; set; } = string.Empty;

    public string RecordedBy { get; set; } = string.Empty;

    public Instant RecordedAt { get; set; }
}

/// <summary><c>fin.fx_run</c>: one revaluation or translation run (BO-FIN-12). A revaluation run lists the journals it posted; a translation run posts nothing.</summary>
internal sealed class FxRunRow
{
    public Guid RunId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string PeriodCode { get; set; } = string.Empty;

    /// <summary>The books of the run, sorted and joined with a comma (the identity of the run together with the period and kind).</summary>
    public string BooksKey { get; set; } = string.Empty;

    public string FunctionalCurrency { get; set; } = string.Empty;

    public string? PresentationCurrency { get; set; }

    public int SequenceNo { get; set; }

    public int LineCount { get; set; }

    public decimal NetAmount { get; set; }

    public Guid[] RateIds { get; set; } = [];

    public Guid[] JournalIds { get; set; } = [];

    public string LegalStatus { get; set; } = string.Empty;

    /// <summary>SHA-256 of the lines; a translation with the same hash is a repeat.</summary>
    public string ContentHash { get; set; } = string.Empty;

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

/// <summary><c>fin.fx_run_line</c>: one book and account of a run.</summary>
internal sealed class FxRunLineRow
{
    public Guid RunId { get; set; }

    public int LineNo { get; set; }

    public string Book { get; set; } = string.Empty;

    public string AccountCode { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public decimal? Original { get; set; }

    public decimal? Rate { get; set; }

    public decimal BeforeAmount { get; set; }

    public decimal AfterAmount { get; set; }

    public decimal Difference { get; set; }
}

internal static class FxModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<FxRateRow>(e =>
        {
            e.ToTable("fx_rate", t =>
            {
                t.HasCheckConstraint("ck_fx_rate_positive", "rate > 0");
                t.HasCheckConstraint("ck_fx_rate_type", "rate_type IN ('SPOT','GROUP_MONTH_END','REFERENCE')");
                t.HasCheckConstraint("ck_fx_rate_status", "legal_status IN ('Settled','Unverified')");
                t.HasCheckConstraint("ck_fx_rate_pair", "base_currency <> quote_currency");
            });
            e.HasKey(r => r.RateId).HasName("pk_fx_rate");
            e.Property(r => r.RateId).HasColumnName("rate_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.BaseCurrency).HasColumnName("base_currency").HasColumnType("char(3)");
            e.Property(r => r.QuoteCurrency).HasColumnName("quote_currency").HasColumnType("char(3)");
            e.Property(r => r.RateDate).HasColumnName("rate_date").HasColumnType("date");
            e.Property(r => r.Rate).HasColumnName("rate").HasColumnType("numeric(19,8)");
            e.Property(r => r.RateType).HasColumnName("rate_type");
            e.Property(r => r.Source).HasColumnName("source");
            e.Property(r => r.LegalStatus).HasColumnName("legal_status");
            e.Property(r => r.RecordedBy).HasColumnName("recorded_by");
            e.Property(r => r.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.BaseCurrency, r.QuoteCurrency, r.RateType, r.RateDate }).IsUnique().HasDatabaseName("ux_fx_rate_day");
        });

        model.Entity<FxRunRow>(e =>
        {
            e.ToTable("fx_run", t =>
            {
                t.HasCheckConstraint("ck_fx_run_kind", "kind IN ('REVALUATION','TRANSLATION')");
                t.HasCheckConstraint("ck_fx_run_status", "legal_status IN ('Settled','Unverified')");
                t.HasCheckConstraint("ck_fx_run_period", "period_code ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
            });
            e.HasKey(r => r.RunId).HasName("pk_fx_run");
            e.Property(r => r.RunId).HasColumnName("run_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.Kind).HasColumnName("kind");
            e.Property(r => r.PeriodCode).HasColumnName("period_code");
            e.Property(r => r.BooksKey).HasColumnName("books_key");
            e.Property(r => r.FunctionalCurrency).HasColumnName("functional_currency").HasColumnType("char(3)");
            e.Property(r => r.PresentationCurrency).HasColumnName("presentation_currency").HasColumnType("char(3)");
            e.Property(r => r.SequenceNo).HasColumnName("sequence_no");
            e.Property(r => r.LineCount).HasColumnName("line_count");
            e.Property(r => r.NetAmount).HasColumnName("net_amount").HasColumnType("numeric(19,2)");
            e.Property(r => r.RateIds).HasColumnName("rate_ids");
            e.Property(r => r.JournalIds).HasColumnName("journal_ids");
            e.Property(r => r.LegalStatus).HasColumnName("legal_status");
            e.Property(r => r.ContentHash).HasColumnName("content_hash").HasColumnType("char(64)");
            e.Property(r => r.CreatedBy).HasColumnName("created_by");
            e.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.Kind, r.PeriodCode, r.BooksKey, r.PresentationCurrency, r.SequenceNo }).IsUnique().HasDatabaseName("ux_fx_run_sequence");
        });

        model.Entity<FxRunLineRow>(e =>
        {
            e.ToTable("fx_run_line");
            e.HasKey(r => new { r.RunId, r.LineNo }).HasName("pk_fx_run_line");
            e.Property(r => r.RunId).HasColumnName("run_id");
            e.Property(r => r.LineNo).HasColumnName("line_no");
            e.Property(r => r.Book).HasColumnName("book");
            e.Property(r => r.AccountCode).HasColumnName("account_code");
            e.Property(r => r.Currency).HasColumnName("currency").HasColumnType("char(3)");
            e.Property(r => r.Original).HasColumnName("original").HasColumnType("numeric(19,2)");
            e.Property(r => r.Rate).HasColumnName("rate").HasColumnType("numeric(19,8)");
            e.Property(r => r.BeforeAmount).HasColumnName("before_amount").HasColumnType("numeric(19,2)");
            e.Property(r => r.AfterAmount).HasColumnName("after_amount").HasColumnType("numeric(19,2)");
            e.Property(r => r.Difference).HasColumnName("difference").HasColumnType("numeric(19,2)");
            e.HasOne<FxRunRow>().WithMany().HasForeignKey(r => r.RunId).HasConstraintName("fk_fx_run_line_run").OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>The FX gain and loss account of the chart (added by the FxRevaluation migration) and the rule code of the revaluation lines.</summary>
internal static class FxAccounts
{
    public const string GainLoss = "GL-6410";

    public const string RuleCode = "FX-REVAL";

    public const string SourceEventType = "FxRevaluation";

    /// <summary>Adds the unrealised FX gain/loss account to every chart (entity and book) that exists; INCOME type, credit normal balance (a net loss shows as a debit).</summary>
    public const string AddAccount =
        """
        INSERT INTO fin.gl_account (legal_entity_code, book, account_code, name_el, name_en, account_type, normal_balance, code_origin, system_only, status, source)
        SELECT DISTINCT legal_entity_code, book, 'GL-6410', 'Μη πραγματοποιηθέντα κέρδη/ζημίες συναλλάγματος', 'Unrealised FX gain / loss (PLACEHOLDER)', 'INCOME', 'CREDIT',
               'TECHNICAL_PLACEHOLDER', true, 'ACTIVE', 'BO-FIN-12: revaluation of foreign-currency monetary balances; not in PRD-09 7.1.4'
          FROM fin.gl_account
        ON CONFLICT DO NOTHING;
        """;

    public const string RemoveAccount = "DELETE FROM fin.gl_account WHERE account_code = 'GL-6410' AND code_origin = 'TECHNICAL_PLACEHOLDER' AND source LIKE 'BO-FIN-12:%' AND NOT EXISTS (SELECT 1 FROM fin.journal_line l WHERE l.account_code = 'GL-6410');";

    public const string Triggers =
        """
        CREATE FUNCTION fin.fx_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'fin.%: FX rates and runs are append-only', TG_TABLE_NAME USING ERRCODE = '55000';
        END $$;

        CREATE TRIGGER trg_fx_rate_append_only BEFORE UPDATE OR DELETE ON fin.fx_rate FOR EACH ROW EXECUTE FUNCTION fin.fx_append_only();
        CREATE TRIGGER trg_fx_run_append_only BEFORE UPDATE OR DELETE ON fin.fx_run FOR EACH ROW EXECUTE FUNCTION fin.fx_append_only();
        CREATE TRIGGER trg_fx_run_line_append_only BEFORE UPDATE OR DELETE ON fin.fx_run_line FOR EACH ROW EXECUTE FUNCTION fin.fx_append_only();
        """;

    public const string DropTriggers =
        """
        DROP TRIGGER IF EXISTS trg_fx_rate_append_only ON fin.fx_rate;
        DROP TRIGGER IF EXISTS trg_fx_run_append_only ON fin.fx_run;
        DROP TRIGGER IF EXISTS trg_fx_run_line_append_only ON fin.fx_run_line;
        DROP FUNCTION IF EXISTS fin.fx_append_only();
        """;
}
