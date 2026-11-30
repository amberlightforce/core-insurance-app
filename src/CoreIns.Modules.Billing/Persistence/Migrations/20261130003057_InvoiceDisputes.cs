using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Billing.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceDisputes : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "invoice_dispute",
                schema: "bil",
                columns: table => new
                {
                    dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    state = table.Column<string>(type: "text", nullable: false),
                    opened_by = table.Column<string>(type: "text", nullable: false),
                    opened_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    released_by = table.Column<string>(type: "text", nullable: true),
                    released_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_dispute", x => x.dispute_id);
                    table.CheckConstraint("ck_invoice_dispute_released", "(state = 'RELEASED') = (released_at IS NOT NULL)");
                    table.CheckConstraint("ck_invoice_dispute_state", "state IN ('OPEN', 'RELEASED')");
                    table.ForeignKey(
                        name: "fk_invoice_dispute_invoice",
                        column: x => x.invoice_id,
                        principalSchema: "bil",
                        principalTable: "invoice",
                        principalColumn: "invoice_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_invoice_dispute_invoice",
                schema: "bil",
                table: "invoice_dispute",
                columns: new[] { "invoice_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ix_invoice_dispute_term",
                schema: "bil",
                table: "invoice_dispute",
                columns: new[] { "term_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ux_invoice_dispute_open_invoice",
                schema: "bil",
                table: "invoice_dispute",
                column: "invoice_id",
                unique: true,
                filter: "state = 'OPEN' AND invoice_item_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_invoice_dispute_open_item",
                schema: "bil",
                table: "invoice_dispute",
                columns: new[] { "invoice_id", "invoice_item_id" },
                unique: true,
                filter: "state = 'OPEN' AND invoice_item_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "invoice_dispute",
                schema: "bil");
        }
    }
}
