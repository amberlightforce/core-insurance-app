using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Claims.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorInvoices : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "vendor_invoice",
                schema: "clm",
                columns: table => new
                {
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vendor_party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_number = table.Column<string>(type: "text", nullable: false),
                    invoice_date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    referral_reason = table.Column<string>(type: "text", nullable: true),
                    reject_reason = table.Column<string>(type: "text", nullable: true),
                    set_id = table.Column<Guid>(type: "uuid", nullable: true),
                    submitted_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vendor_invoice", x => x.invoice_id);
                    table.CheckConstraint("ck_vendor_invoice_amount", "amount > 0 AND currency = 'EUR'");
                    table.CheckConstraint("ck_vendor_invoice_approved", "(status = 'APPROVED') = (set_id IS NOT NULL)");
                    table.CheckConstraint("ck_vendor_invoice_decided", "status NOT IN ('APPROVED', 'REJECTED') OR (decided_at IS NOT NULL AND decided_by IS NOT NULL)");
                    table.CheckConstraint("ck_vendor_invoice_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_vendor_invoice_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_vendor_invoice_referral", "referral_reason IS NULL OR referral_reason IN ('OVER_ESTIMATE', 'NO_ESTIMATE')");
                    table.CheckConstraint("ck_vendor_invoice_referred", "status <> 'REFERRED' OR referral_reason IS NOT NULL");
                    table.CheckConstraint("ck_vendor_invoice_rejected", "(status = 'REJECTED') = (reject_reason IS NOT NULL)");
                    table.CheckConstraint("ck_vendor_invoice_status", "status IN ('SUBMITTED', 'REFERRED', 'APPROVED', 'REJECTED')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_vendor_invoice_claim",
                schema: "clm",
                table: "vendor_invoice",
                columns: new[] { "legal_entity_id", "claim_id" });

            migrationBuilder.CreateIndex(
                name: "ix_vendor_invoice_service",
                schema: "clm",
                table: "vendor_invoice",
                columns: new[] { "legal_entity_id", "service_id" });

            migrationBuilder.CreateIndex(
                name: "ux_vendor_invoice_number",
                schema: "clm",
                table: "vendor_invoice",
                columns: new[] { "legal_entity_id", "vendor_party_id", "invoice_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_vendor_invoice_set",
                schema: "clm",
                table: "vendor_invoice",
                column: "set_id",
                unique: true,
                filter: "set_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vendor_invoice",
                schema: "clm");
        }
    }
}
