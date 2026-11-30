using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.Persistence;

/// <summary>
/// One commission calculation line (BO-BIL-16): the commission earned by a producer on a collected invoice item (COMMISSION) or taken back on a credit
/// note (CLAWBACK, negative). A line is written once; the unique key on (source, kind, producer) makes a repeat run add nothing.
/// </summary>
internal sealed class CommissionLineRow
{
    public Guid LineId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid StatementId { get; set; }

    public string ProducerCode { get; set; } = string.Empty;

    /// <summary>The month, <c>yyyy-MM</c>.</summary>
    public string Period { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public Guid PolicyId { get; set; }

    public string? InvoiceNumber { get; set; }

    /// <summary>The collection line (COMMISSION) or the credit-note invoice (CLAWBACK) the line comes from.</summary>
    public Guid SourceId { get; set; }

    public decimal Base { get; set; }

    public decimal SharePct { get; set; }

    public decimal RatePct { get; set; }

    public decimal Commission { get; set; }

    public Guid? AgreementVersionId { get; set; }

    /// <summary>The explanation lines, joined by a line feed.</summary>
    public string Explanation { get; set; } = string.Empty;

    public Instant CalculatedAt { get; set; }

    public string CalculatedBy { get; set; } = string.Empty;
}

/// <summary>The commission statement of a producer code, month and currency; the totals are those of its lines and move while lines are added.</summary>
internal sealed class CommissionStatementRow
{
    public Guid StatementId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string ProducerCode { get; set; } = string.Empty;

    public string Period { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public decimal Earned { get; set; }

    public decimal ClawedBack { get; set; }

    public decimal Commission { get; set; }

    public int LineCount { get; set; }

    public string State { get; set; } = CommissionStatementStates.Calculated;

    public Instant CalculatedAt { get; set; }
}

/// <summary>An intermediary's dispute of commission lines; the lines are held by it.</summary>
internal sealed class CommissionDisputeRow
{
    public Guid DisputeId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid StatementId { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string State { get; set; } = "OPEN";

    public string OpenedBy { get; set; } = string.Empty;

    public Instant OpenedAt { get; set; }
}

/// <summary>A line held by a dispute. A line is in at most one dispute (the key is the line).</summary>
internal sealed class CommissionDisputeLineRow
{
    public Guid DisputeId { get; set; }

    public Guid LineId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }
}

internal static class CommissionStatementStates
{
    public const string Calculated = "CALCULATED";
}

internal static class CommissionLineKinds
{
    public const string Commission = "COMMISSION";
    public const string Clawback = "CLAWBACK";
}

internal static class CommissionModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<CommissionStatementRow>(e =>
        {
            e.ToTable("commission_statement", t =>
            {
                t.HasCheckConstraint("ck_commission_statement_currency", "currency ~ '^[A-Z]{3}$'");
                t.HasCheckConstraint("ck_commission_statement_period", "period ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                t.HasCheckConstraint("ck_commission_statement_state", "state IN ('CALCULATED')");
                t.HasCheckConstraint("ck_commission_statement_total", "commission = earned - clawed_back AND earned >= 0 AND clawed_back >= 0");
            });
            e.HasKey(r => r.StatementId).HasName("pk_commission_statement");
            SnakeCase(e);
            e.Property(r => r.Currency).HasColumnType("char(3)");
            e.Property(r => r.Period).HasColumnType("char(7)");
            e.Property(r => r.Earned).HasColumnType("numeric(19,4)");
            e.Property(r => r.ClawedBack).HasColumnType("numeric(19,4)");
            e.Property(r => r.Commission).HasColumnType("numeric(19,4)");
            e.Property(r => r.CalculatedAt).HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.ProducerCode, r.Period, r.Currency }).IsUnique().HasDatabaseName("ux_commission_statement_key");
        });

        model.Entity<CommissionLineRow>(e =>
        {
            e.ToTable("commission_calculation", t =>
            {
                t.HasCheckConstraint("ck_commission_calculation_kind", "kind IN ('COMMISSION', 'CLAWBACK')");
                t.HasCheckConstraint("ck_commission_calculation_sign", "(kind = 'COMMISSION' AND commission >= 0) OR (kind = 'CLAWBACK' AND commission <= 0)");
                t.HasCheckConstraint("ck_commission_calculation_currency", "currency ~ '^[A-Z]{3}$'");
                t.HasCheckConstraint("ck_commission_calculation_rate", "rate_pct >= 0 AND share_pct >= 0");
            });
            e.HasKey(r => r.LineId).HasName("pk_commission_calculation");
            SnakeCase(e);
            e.Property(r => r.Currency).HasColumnType("char(3)");
            e.Property(r => r.Period).HasColumnType("char(7)");
            e.Property(r => r.Base).HasColumnType("numeric(19,4)");
            e.Property(r => r.SharePct).HasColumnType("numeric(9,4)");
            e.Property(r => r.RatePct).HasColumnType("numeric(9,4)");
            e.Property(r => r.Commission).HasColumnType("numeric(19,4)");
            e.Property(r => r.CalculatedAt).HasColumnType("timestamptz");
            // A source (collection line or credit note) is calculated once per producer and kind: a repeat run adds nothing.
            e.HasIndex(r => new { r.LegalEntityId, r.Kind, r.SourceId, r.ProducerCode }).IsUnique().HasDatabaseName("ux_commission_calculation_source");
            e.HasIndex(r => new { r.LegalEntityId, r.ProducerCode, r.Period, r.Currency }).HasDatabaseName("ix_commission_calculation_statement_key");
            e.HasIndex(r => r.StatementId).HasDatabaseName("ix_commission_calculation_statement");
            e.HasOne<CommissionStatementRow>().WithMany().HasForeignKey(r => r.StatementId).HasConstraintName("fk_commission_calculation_statement").OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<CommissionDisputeRow>(e =>
        {
            e.ToTable("commission_dispute", t => t.HasCheckConstraint("ck_commission_dispute_state", "state IN ('OPEN')"));
            e.HasKey(r => r.DisputeId).HasName("pk_commission_dispute");
            SnakeCase(e);
            e.Property(r => r.OpenedAt).HasColumnType("timestamptz");
            e.HasIndex(r => r.StatementId).HasDatabaseName("ix_commission_dispute_statement");
            e.HasOne<CommissionStatementRow>().WithMany().HasForeignKey(r => r.StatementId).HasConstraintName("fk_commission_dispute_statement").OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<CommissionDisputeLineRow>(e =>
        {
            e.ToTable("commission_dispute_line");
            e.HasKey(r => r.LineId).HasName("pk_commission_dispute_line");
            SnakeCase(e);
            e.HasIndex(r => r.DisputeId).HasDatabaseName("ix_commission_dispute_line_dispute");
            e.HasOne<CommissionDisputeRow>().WithMany().HasForeignKey(r => r.DisputeId).HasConstraintName("fk_commission_dispute_line_dispute").OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CommissionLineRow>().WithMany().HasForeignKey(r => r.LineId).HasConstraintName("fk_commission_dispute_line_line").OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void SnakeCase<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e)
        where T : class
    {
        foreach (var p in e.Metadata.GetProperties())
        {
            p.SetColumnName(System.Text.RegularExpressions.Regex.Replace(p.Name, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant());
        }
    }
}
