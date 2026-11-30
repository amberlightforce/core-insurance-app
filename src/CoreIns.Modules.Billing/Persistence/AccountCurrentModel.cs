using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.Persistence;

/// <summary>
/// A frozen account-current statement (BO-BIL-15b): the figures of one producer code, month and currency as they stood when the FIN period
/// closed. Written once, never changed; an open period has no row (its statement is derived live from the collections).
/// </summary>
internal sealed class AccountCurrentRow
{
    public Guid StatementId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string ProducerCode { get; set; } = string.Empty;

    /// <summary>The month, <c>yyyy-MM</c>.</summary>
    public string Period { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public BusinessDate PeriodFrom { get; set; }

    public BusinessDate PeriodTo { get; set; }

    public decimal PremiumBilled { get; set; }

    public decimal Commission { get; set; }

    public decimal Collected { get; set; }

    public decimal Balance { get; set; }

    public int ItemCount { get; set; }

    public Instant FrozenAt { get; set; }

    public string FrozenBy { get; set; } = string.Empty;
}

/// <summary>One collected line of a frozen statement; the item id is the id of the collection line it comes from.</summary>
internal sealed class AccountCurrentItemRow
{
    public Guid ItemId { get; set; }

    public Guid StatementId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string? InvoiceNumber { get; set; }

    public BusinessDate? CollectedOn { get; set; }

    public decimal Billed { get; set; }

    public decimal Collected { get; set; }

    public string Status { get; set; } = string.Empty;
}

/// <summary>An intermediary's dispute of statement items (BO-BIL-15b). Items are held by it; the review task is in the Work queue.</summary>
internal sealed class AccountCurrentDisputeRow
{
    public Guid DisputeId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>The statement as addressed by the caller (a frozen id, or producerCode~period~currency).</summary>
    public string StatementRef { get; set; } = string.Empty;

    public string ProducerCode { get; set; } = string.Empty;

    public string Period { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string State { get; set; } = AccountCurrentDisputeStates.Open;

    public Guid? WorkActivityId { get; set; }

    public string OpenedBy { get; set; } = string.Empty;

    public Instant OpenedAt { get; set; }
}

/// <summary>An item held by a dispute. An item is in at most one dispute (the unique key on the item).</summary>
internal sealed class AccountCurrentDisputeItemRow
{
    public Guid DisputeId { get; set; }

    public Guid ItemId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }
}

internal static class AccountCurrentDisputeStates
{
    public const string Open = "OPEN";
}

internal static class AccountCurrentModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<AccountCurrentRow>(e =>
        {
            e.ToTable("account_current", t =>
            {
                t.HasCheckConstraint("ck_account_current_currency", "currency ~ '^[A-Z]{3}$'");
                t.HasCheckConstraint("ck_account_current_period", "period ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                t.HasCheckConstraint("ck_account_current_balance", "balance = premium_billed - commission - collected");
            });
            e.HasKey(r => r.StatementId).HasName("pk_account_current");
            SnakeCase(e);
            e.Property(r => r.Currency).HasColumnType("char(3)");
            e.Property(r => r.Period).HasColumnType("char(7)");
            e.Property(r => r.PremiumBilled).HasColumnType("numeric(19,4)");
            e.Property(r => r.Commission).HasColumnType("numeric(19,4)");
            e.Property(r => r.Collected).HasColumnType("numeric(19,4)");
            e.Property(r => r.Balance).HasColumnType("numeric(19,4)");
            e.Property(r => r.FrozenAt).HasColumnType("timestamptz");
            // One statement per producer code, month and currency: a concurrent freeze loses on this key.
            e.HasIndex(r => new { r.LegalEntityId, r.ProducerCode, r.Period, r.Currency }).IsUnique().HasDatabaseName("ux_account_current_key");
        });

        model.Entity<AccountCurrentItemRow>(e =>
        {
            e.ToTable("account_current_item", t =>
            {
                t.HasCheckConstraint("ck_account_current_item_status", "status IN ('APPLIED', 'SUSPENSE')");
            });
            e.HasKey(r => r.ItemId).HasName("pk_account_current_item");
            SnakeCase(e);
            e.Property(r => r.Billed).HasColumnType("numeric(19,4)");
            e.Property(r => r.Collected).HasColumnType("numeric(19,4)");
            e.HasIndex(r => r.StatementId).HasDatabaseName("ix_account_current_item_statement");
            e.HasOne<AccountCurrentRow>().WithMany().HasForeignKey(r => r.StatementId).HasConstraintName("fk_account_current_item_statement").OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<AccountCurrentDisputeRow>(e =>
        {
            e.ToTable("account_current_dispute", t =>
            {
                t.HasCheckConstraint("ck_account_current_dispute_state", "state IN ('OPEN')");
                t.HasCheckConstraint("ck_account_current_dispute_period", "period ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
            });
            e.HasKey(r => r.DisputeId).HasName("pk_account_current_dispute");
            SnakeCase(e);
            e.Property(r => r.Currency).HasColumnType("char(3)");
            e.Property(r => r.Period).HasColumnType("char(7)");
            e.Property(r => r.OpenedAt).HasColumnType("timestamptz");
            e.HasIndex(r => new { r.LegalEntityId, r.ProducerCode, r.Period }).HasDatabaseName("ix_account_current_dispute_producer");
        });

        model.Entity<AccountCurrentDisputeItemRow>(e =>
        {
            e.ToTable("account_current_dispute_item");
            e.HasKey(r => r.ItemId).HasName("pk_account_current_dispute_item");
            SnakeCase(e);
            e.HasIndex(r => r.DisputeId).HasDatabaseName("ix_account_current_dispute_item_dispute");
            e.HasOne<AccountCurrentDisputeRow>().WithMany().HasForeignKey(r => r.DisputeId).HasConstraintName("fk_account_current_dispute_item_dispute").OnDelete(DeleteBehavior.Restrict);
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
