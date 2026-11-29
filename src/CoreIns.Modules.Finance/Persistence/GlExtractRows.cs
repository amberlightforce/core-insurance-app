using CoreIns.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Persistence;

/// <summary><c>fin.gl_extract</c>: one summarised GL file of a locked period for a target (BO-FIN-13). The bytes are kept so a replay returns them unchanged; only the acknowledgement fields change.</summary>
internal sealed class GlExtractRow
{
    public Guid ExtractId { get; set; }

    public Guid LegalEntityId { get; set; }

    public string PeriodCode { get; set; } = string.Empty;

    public string Target { get; set; } = string.Empty;

    /// <summary>The book of the extract, or <c>*</c> for all books.</summary>
    public string Book { get; set; } = string.Empty;

    public int SequenceNo { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public int LineCount { get; set; }

    public decimal TotalDebit { get; set; }

    public decimal TotalCredit { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public byte[] Content { get; set; } = [];

    public string LegalStatus { get; set; } = string.Empty;

    public string? Reason { get; set; }

    /// <summary>The lock count of the period when the extract was made; a corrective extract needs a higher one (the period was reopened and locked again).</summary>
    public int LockCount { get; set; }

    public string GeneratedBy { get; set; } = string.Empty;

    public Instant GeneratedAt { get; set; }

    public string? AckReference { get; set; }

    public string? AckMessage { get; set; }

    public string? AckedBy { get; set; }

    public Instant? AckedAt { get; set; }

    public int RecordVersion { get; set; }
}

/// <summary><c>fin.gl_extract_line</c>: one summarised line (book and account) of an extract; the sum over the live extracts of a period equals its trial balance.</summary>
internal sealed class GlExtractLineRow
{
    public Guid ExtractId { get; set; }

    public int LineNo { get; set; }

    public string Book { get; set; } = string.Empty;

    public string AccountCode { get; set; } = string.Empty;

    public decimal Debit { get; set; }

    public decimal Credit { get; set; }
}

internal static class GlExtractModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<GlExtractRow>(e =>
        {
            e.ToTable("gl_extract", t =>
            {
                t.HasCheckConstraint("ck_gl_extract_status", "status IN ('GENERATED','ACKNOWLEDGED','REJECTED')");
                t.HasCheckConstraint("ck_gl_extract_kind", "kind IN ('INITIAL','CORRECTIVE')");
                t.HasCheckConstraint("ck_gl_extract_period", "period_code ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                t.HasCheckConstraint("ck_gl_extract_hash", "sha256 ~ '^[0-9a-f]{64}$'");
            });
            e.HasKey(r => r.ExtractId).HasName("pk_gl_extract");
            e.Property(r => r.ExtractId).HasColumnName("extract_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.PeriodCode).HasColumnName("period_code");
            e.Property(r => r.Target).HasColumnName("target");
            e.Property(r => r.Book).HasColumnName("book");
            e.Property(r => r.SequenceNo).HasColumnName("sequence_no");
            e.Property(r => r.Kind).HasColumnName("kind");
            e.Property(r => r.Status).HasColumnName("status");
            e.Property(r => r.Currency).HasColumnName("currency").HasColumnType("char(3)");
            e.Property(r => r.LineCount).HasColumnName("line_count");
            e.Property(r => r.TotalDebit).HasColumnName("total_debit").HasColumnType("numeric(19,2)");
            e.Property(r => r.TotalCredit).HasColumnName("total_credit").HasColumnType("numeric(19,2)");
            e.Property(r => r.FileName).HasColumnName("file_name");
            e.Property(r => r.ContentType).HasColumnName("content_type");
            e.Property(r => r.Sha256).HasColumnName("sha256");
            e.Property(r => r.Content).HasColumnName("content").HasColumnType("bytea");
            e.Property(r => r.LegalStatus).HasColumnName("legal_status");
            e.Property(r => r.Reason).HasColumnName("reason");
            e.Property(r => r.LockCount).HasColumnName("lock_count");
            e.Property(r => r.GeneratedBy).HasColumnName("generated_by");
            e.Property(r => r.GeneratedAt).HasColumnName("generated_at").HasColumnType("timestamptz");
            e.Property(r => r.AckReference).HasColumnName("ack_reference");
            e.Property(r => r.AckMessage).HasColumnName("ack_message");
            e.Property(r => r.AckedBy).HasColumnName("acked_by");
            e.Property(r => r.AckedAt).HasColumnName("acked_at").HasColumnType("timestamptz");
            e.Property(r => r.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            e.HasIndex(r => new { r.LegalEntityId, r.PeriodCode, r.Target, r.Book, r.SequenceNo }).IsUnique().HasDatabaseName("ux_gl_extract_sequence");
        });

        model.Entity<GlExtractLineRow>(e =>
        {
            e.ToTable("gl_extract_line");
            e.HasKey(r => new { r.ExtractId, r.LineNo }).HasName("pk_gl_extract_line");
            e.Property(r => r.ExtractId).HasColumnName("extract_id");
            e.Property(r => r.LineNo).HasColumnName("line_no");
            e.Property(r => r.Book).HasColumnName("book");
            e.Property(r => r.AccountCode).HasColumnName("account_code");
            e.Property(r => r.Debit).HasColumnName("debit").HasColumnType("numeric(19,2)");
            e.Property(r => r.Credit).HasColumnName("credit").HasColumnType("numeric(19,2)");
            e.HasOne<GlExtractRow>().WithMany().HasForeignKey(r => r.ExtractId).HasConstraintName("fk_gl_extract_line_extract").OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>Trigger of the extract table: an extract is never deleted and its file and figures never change; only the acknowledgement does.</summary>
internal static class GlExtractSql
{
    public const string Triggers =
        """
        CREATE FUNCTION fin.gl_extract_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP = 'DELETE' THEN
                RAISE EXCEPTION 'fin.gl_extract: an extract is never deleted' USING ERRCODE = '55000';
            END IF;
            IF NEW.content IS DISTINCT FROM OLD.content OR NEW.sha256 IS DISTINCT FROM OLD.sha256 OR NEW.period_code IS DISTINCT FROM OLD.period_code
               OR NEW.target IS DISTINCT FROM OLD.target OR NEW.book IS DISTINCT FROM OLD.book OR NEW.sequence_no IS DISTINCT FROM OLD.sequence_no
               OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.total_debit IS DISTINCT FROM OLD.total_debit OR NEW.total_credit IS DISTINCT FROM OLD.total_credit
               OR NEW.line_count IS DISTINCT FROM OLD.line_count OR NEW.lock_count IS DISTINCT FROM OLD.lock_count THEN
                RAISE EXCEPTION 'fin.gl_extract: the file of an extract is frozen; only its acknowledgement changes' USING ERRCODE = '55000';
            END IF;
            RETURN NEW;
        END $$;

        CREATE TRIGGER trg_gl_extract_freeze BEFORE UPDATE OR DELETE ON fin.gl_extract FOR EACH ROW EXECUTE FUNCTION fin.gl_extract_freeze();
        """;

    public const string DropTriggers =
        """
        DROP TRIGGER IF EXISTS trg_gl_extract_freeze ON fin.gl_extract;
        DROP FUNCTION IF EXISTS fin.gl_extract_freeze();
        """;
}
