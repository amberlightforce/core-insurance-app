using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Claims.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorServices : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "service_request",
                schema: "clm",
                columns: table => new
                {
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exposure_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service_type = table.Column<string>(type: "text", nullable: false),
                    vendor_party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    estimate_amount = table.Column<decimal>(type: "numeric(19,4)", nullable: true),
                    estimate_currency = table.Column<string>(type: "char(3)", nullable: true),
                    scheduled_for = table.Column<DateOnly>(type: "date", nullable: true),
                    payee_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    masked_iban = table.Column<string>(type: "text", nullable: true),
                    payee_verification = table.Column<string>(type: "text", nullable: true),
                    cancel_reason = table.Column<string>(type: "text", nullable: true),
                    requested_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    accepted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_request", x => x.service_id);
                    table.CheckConstraint("ck_service_request_accepted", "status NOT IN ('ACCEPTED', 'COMPLETED') OR accepted_at IS NOT NULL");
                    table.CheckConstraint("ck_service_request_cancelled", "status <> 'CANCELLED' OR (cancelled_at IS NOT NULL AND cancel_reason IS NOT NULL)");
                    table.CheckConstraint("ck_service_request_completed", "status <> 'COMPLETED' OR completed_at IS NOT NULL");
                    table.CheckConstraint("ck_service_request_estimate", "(estimate_amount IS NULL) = (estimate_currency IS NULL) AND (estimate_amount IS NULL OR estimate_amount > 0)");
                    table.CheckConstraint("ck_service_request_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_service_request_masked_iban", "masked_iban IS NULL OR masked_iban !~ '^[A-Z]{2}[0-9]{2}[A-Z0-9]{10,}$'");
                    table.CheckConstraint("ck_service_request_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_service_request_status", "status IN ('REQUESTED', 'ACCEPTED', 'COMPLETED', 'CANCELLED')");
                    table.CheckConstraint("ck_service_request_type", "service_type IN ('REPAIRER', 'ASSESSOR', 'TOW')");
                });

            migrationBuilder.CreateTable(
                name: "vendor_ref",
                schema: "clm",
                columns: table => new
                {
                    vendor_ref_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vendor_party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vendor_name = table.Column<string>(type: "text", nullable: false),
                    payee_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vendor_ref", x => x.vendor_ref_id);
                    table.CheckConstraint("ck_vendor_ref_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_vendor_ref_record_version", "record_version >= 1");
                });

            migrationBuilder.CreateIndex(
                name: "ix_service_request_claim",
                schema: "clm",
                table: "service_request",
                columns: new[] { "legal_entity_id", "claim_id", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ix_service_request_vendor",
                schema: "clm",
                table: "service_request",
                columns: new[] { "legal_entity_id", "vendor_party_id" });

            migrationBuilder.CreateIndex(
                name: "ux_vendor_ref_party",
                schema: "clm",
                table: "vendor_ref",
                columns: new[] { "legal_entity_id", "vendor_party_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "service_request",
                schema: "clm");

            migrationBuilder.DropTable(
                name: "vendor_ref",
                schema: "clm");
        }
    }
}
