using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Migration.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MisdirectedPayments : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "misdirected_payment",
                schema: "mig",
                columns: table => new
                {
                    reroute_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_number = table.Column<string>(type: "text", nullable: false),
                    billing_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_key = table.Column<string>(type: "text", nullable: false),
                    master_state = table.Column<string>(type: "text", nullable: false),
                    route_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    value_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    handoff_id = table.Column<string>(type: "text", nullable: true),
                    handoff_note = table.Column<string>(type: "text", nullable: true),
                    legacy_reference = table.Column<string>(type: "text", nullable: true),
                    detected_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    handed_off_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    acknowledged_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    acknowledged_by = table.Column<string>(type: "text", nullable: true),
                    source_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_misdirected_payment", x => x.reroute_id);
                    table.CheckConstraint("ck_misdirected_payment_status", "status IN ('HELD','HANDED_OFF','ACKNOWLEDGED')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_misdirected_payment_status",
                schema: "mig",
                table: "misdirected_payment",
                columns: new[] { "legal_entity_id", "status", "detected_at" });

            migrationBuilder.CreateIndex(
                name: "ux_misdirected_payment_receipt",
                schema: "mig",
                table: "misdirected_payment",
                columns: new[] { "legal_entity_id", "receipt_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "misdirected_payment",
                schema: "mig");
        }
    }
}
