using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.Persistence;

/// <summary>Line outcomes of an intermediary collection report (BO-BIL-15a).</summary>
internal static class CollectionLineStates
{
    /// <summary>The money was allocated to the invoice named on the line.</summary>
    public const string Applied = "APPLIED";

    /// <summary>The money was recorded but waits in suspense (unknown invoice, or an amount that is not the open amount).</summary>
    public const string Suspense = "SUSPENSE";

    /// <summary>The line is invalid or the payment could not be recorded; nothing was posted for it.</summary>
    public const string Rejected = "REJECTED";
}

/// <summary>
/// A premium collection report of an intermediary (BO-BIL-15a, agency bill). One report per legal entity, producer code and reference (the
/// intermediary's own number); the content hash lets a retry with other content be told from a replay. Append-only.
/// </summary>
internal sealed class IntermediaryCollectionRow
{
    public Guid CollectionId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string ProducerCode { get; set; } = string.Empty;

    public string ReportRef { get; set; } = string.Empty;

    /// <summary>REPORT (structured) or FILE (CSV).</summary>
    public string Source { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public BusinessDate ReportDate { get; set; }

    public string Currency { get; set; } = string.Empty;

    /// <summary>The remittance total the intermediary stated, when it did.</summary>
    public decimal? ReportedTotal { get; set; }

    public string? BankReference { get; set; }

    public int LineCount { get; set; }

    public int AppliedCount { get; set; }

    public int SuspenseCount { get; set; }

    public int RejectedCount { get; set; }

    public decimal AppliedAmount { get; set; }

    public decimal SuspenseAmount { get; set; }

    public Instant ReportedAt { get; set; }

    public string ReportedBy { get; set; } = string.Empty;
}

/// <summary>One line of a collection report with its outcome. The amount is the reported amount (it may be unparsable text on a rejected file line, then <see cref="Amount"/> is 0).</summary>
internal sealed class IntermediaryCollectionLineRow
{
    public Guid LineId { get; set; }

    public Guid CollectionId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public int LineNo { get; set; }

    public string? InvoiceNumber { get; set; }

    public string? InsuredReference { get; set; }

    public BusinessDate? CollectedOn { get; set; }

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public PaymentId? ReceiptId { get; set; }

    public Guid? SuspenseItemId { get; set; }

    public string? ErrorCode { get; set; }

    public string? Message { get; set; }
}

internal static class IntermediaryCollectionModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<IntermediaryCollectionRow>(e =>
        {
            e.ToTable("intermediary_collection", t =>
            {
                t.HasCheckConstraint("ck_intermediary_collection_source", "source IN ('REPORT', 'FILE')");
                t.HasCheckConstraint("ck_intermediary_collection_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                t.HasCheckConstraint("ck_intermediary_collection_currency", "currency ~ '^[A-Z]{3}$'");
                t.HasCheckConstraint("ck_intermediary_collection_counts", "line_count >= 0 AND applied_count + suspense_count + rejected_count = line_count");
                t.HasCheckConstraint("ck_intermediary_collection_amounts", "applied_amount >= 0 AND suspense_amount >= 0");
            });
            e.HasKey(r => r.CollectionId).HasName("pk_intermediary_collection");
            SnakeCase(e);
            e.Property(r => r.Currency).HasColumnType("char(3)");
            e.Property(r => r.ContentHash).HasColumnType("char(64)");
            e.Property(r => r.ReportedTotal).HasColumnType("numeric(19,4)");
            e.Property(r => r.AppliedAmount).HasColumnType("numeric(19,4)");
            e.Property(r => r.SuspenseAmount).HasColumnType("numeric(19,4)");
            e.Property(r => r.ReportedAt).HasColumnType("timestamptz");
            // One report per producer code and reference: a second one is a duplicate (the handler refuses it; this is the backstop).
            e.HasIndex(r => new { r.LegalEntityId, r.ProducerCode, r.ReportRef }).IsUnique().HasDatabaseName("ux_intermediary_collection_ref");
        });

        model.Entity<IntermediaryCollectionLineRow>(e =>
        {
            e.ToTable("intermediary_collection_line", t =>
            {
                t.HasCheckConstraint("ck_intermediary_collection_line_status", "status IN ('APPLIED', 'SUSPENSE', 'REJECTED')");
                t.HasCheckConstraint("ck_intermediary_collection_line_amount", "amount >= 0");
                t.HasCheckConstraint("ck_intermediary_collection_line_currency", "currency ~ '^[A-Z]{3}$'");
            });
            e.HasKey(r => r.LineId).HasName("pk_intermediary_collection_line");
            SnakeCase(e);
            e.Property(r => r.Amount).HasColumnType("numeric(19,4)");
            e.Property(r => r.Currency).HasColumnType("char(3)");
            e.HasIndex(r => new { r.CollectionId, r.LineNo }).IsUnique().HasDatabaseName("ux_intermediary_collection_line_no");
            e.HasIndex(r => r.ReceiptId).HasDatabaseName("ix_intermediary_collection_line_receipt");
            e.HasOne<IntermediaryCollectionRow>().WithMany().HasForeignKey(r => r.CollectionId).HasConstraintName("fk_intermediary_collection_line_collection").OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ReceiptRow>().WithMany().HasForeignKey(r => r.ReceiptId).HasConstraintName("fk_intermediary_collection_line_receipt").OnDelete(DeleteBehavior.Restrict);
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
