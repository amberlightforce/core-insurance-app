using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Billing.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IntermediaryCollections : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "intermediary_collection",
                schema: "bil",
                columns: table => new
                {
                    collection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    producer_code = table.Column<string>(type: "text", nullable: false),
                    report_ref = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "char(64)", nullable: false),
                    report_date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    reported_total = table.Column<decimal>(type: "numeric(19,4)", nullable: true),
                    bank_reference = table.Column<string>(type: "text", nullable: true),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    applied_count = table.Column<int>(type: "integer", nullable: false),
                    suspense_count = table.Column<int>(type: "integer", nullable: false),
                    rejected_count = table.Column<int>(type: "integer", nullable: false),
                    applied_amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    suspense_amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    reported_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    reported_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intermediary_collection", x => x.collection_id);
                    table.CheckConstraint("ck_intermediary_collection_amounts", "applied_amount >= 0 AND suspense_amount >= 0");
                    table.CheckConstraint("ck_intermediary_collection_counts", "line_count >= 0 AND applied_count + suspense_count + rejected_count = line_count");
                    table.CheckConstraint("ck_intermediary_collection_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_intermediary_collection_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_intermediary_collection_source", "source IN ('REPORT', 'FILE')");
                });

            migrationBuilder.CreateTable(
                name: "intermediary_collection_line",
                schema: "bil",
                columns: table => new
                {
                    line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    collection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    invoice_number = table.Column<string>(type: "text", nullable: true),
                    insured_reference = table.Column<string>(type: "text", nullable: true),
                    collected_on = table.Column<DateOnly>(type: "date", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    suspense_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    message = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intermediary_collection_line", x => x.line_id);
                    table.CheckConstraint("ck_intermediary_collection_line_amount", "amount >= 0");
                    table.CheckConstraint("ck_intermediary_collection_line_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_intermediary_collection_line_status", "status IN ('APPLIED', 'SUSPENSE', 'REJECTED')");
                    table.ForeignKey(
                        name: "fk_intermediary_collection_line_collection",
                        column: x => x.collection_id,
                        principalSchema: "bil",
                        principalTable: "intermediary_collection",
                        principalColumn: "collection_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intermediary_collection_line_receipt",
                        column: x => x.receipt_id,
                        principalSchema: "bil",
                        principalTable: "receipt",
                        principalColumn: "receipt_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_intermediary_collection_ref",
                schema: "bil",
                table: "intermediary_collection",
                columns: new[] { "legal_entity_id", "producer_code", "report_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_intermediary_collection_line_receipt",
                schema: "bil",
                table: "intermediary_collection_line",
                column: "receipt_id");

            migrationBuilder.CreateIndex(
                name: "ux_intermediary_collection_line_no",
                schema: "bil",
                table: "intermediary_collection_line",
                columns: new[] { "collection_id", "line_no" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "intermediary_collection_line",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "intermediary_collection",
                schema: "bil");
        }
    }
}
