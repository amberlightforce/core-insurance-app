using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.Persistence;

/// <summary>States of an invoice dispute (BO-BIL-05).</summary>
internal static class InvoiceDisputeStates
{
    public const string Open = "OPEN";
    public const string Released = "RELEASED";

    /// <summary>Prefix of the delinquency hold reason a dispute places; only a hold with this prefix is lifted when the last dispute is released.</summary>
    public const string HoldReasonPrefix = "INVOICE-DISPUTE";
}

/// <summary>
/// A customer dispute of an invoice (BO-BIL-05): the whole invoice (<see cref="InvoiceItemId"/> null) or one item. An open dispute leaves its amount
/// out of the arrears the non-payment process chases; the invoice itself does not change state.
/// </summary>
internal sealed class InvoiceDisputeRow
{
    public Guid DisputeId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public InvoiceId InvoiceId { get; set; }

    public PolicyTermId TermId { get; set; }

    public Guid? InvoiceItemId { get; set; }

    public string ReasonCode { get; set; } = string.Empty;

    public string? Comment { get; set; }

    public string State { get; set; } = string.Empty;

    public string OpenedBy { get; set; } = string.Empty;

    public Instant OpenedAt { get; set; }

    public string? ReleasedBy { get; set; }

    public Instant? ReleasedAt { get; set; }
}

internal static class InvoiceDisputeModel
{
    public static void Configure(ModelBuilder model) =>
        model.Entity<InvoiceDisputeRow>(e =>
        {
            e.ToTable("invoice_dispute", t =>
            {
                t.HasCheckConstraint("ck_invoice_dispute_state", "state IN ('OPEN', 'RELEASED')");
                t.HasCheckConstraint("ck_invoice_dispute_released", "(state = 'RELEASED') = (released_at IS NOT NULL)");
            });
            e.HasKey(r => r.DisputeId).HasName("pk_invoice_dispute");
            foreach (var p in e.Metadata.GetProperties())
            {
                p.SetColumnName(System.Text.RegularExpressions.Regex.Replace(p.Name, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant());
            }

            e.Property(r => r.ReasonCode).HasMaxLength(40);
            e.Property(r => r.Comment).HasMaxLength(500);
            e.Property(r => r.OpenedAt).HasColumnType("timestamptz");
            e.Property(r => r.ReleasedAt).HasColumnType("timestamptz");
            e.HasIndex(r => new { r.InvoiceId, r.State }).HasDatabaseName("ix_invoice_dispute_invoice");
            e.HasIndex(r => new { r.TermId, r.State }).HasDatabaseName("ix_invoice_dispute_term");
            e.HasIndex(r => new { r.InvoiceId, r.InvoiceItemId }).IsUnique().HasDatabaseName("ux_invoice_dispute_open_item")
                .HasFilter("state = 'OPEN' AND invoice_item_id IS NOT NULL");
            e.HasIndex(r => r.InvoiceId).IsUnique().HasDatabaseName("ux_invoice_dispute_open_invoice")
                .HasFilter("state = 'OPEN' AND invoice_item_id IS NULL");
            e.HasOne<InvoiceRow>().WithMany().HasForeignKey(r => r.InvoiceId).HasConstraintName("fk_invoice_dispute_invoice").OnDelete(DeleteBehavior.Restrict);
        });
}
