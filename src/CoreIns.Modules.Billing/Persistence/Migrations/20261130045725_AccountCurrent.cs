using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Billing.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountCurrent : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "account_current",
                schema: "bil",
                columns: table => new
                {
                    statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    producer_code = table.Column<string>(type: "text", nullable: false),
                    period = table.Column<string>(type: "char(7)", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    premium_billed = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    commission = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    collected = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    balance = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    item_count = table.Column<int>(type: "integer", nullable: false),
                    frozen_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    frozen_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_account_current", x => x.statement_id);
                    table.CheckConstraint("ck_account_current_balance", "balance = premium_billed - commission - collected");
                    table.CheckConstraint("ck_account_current_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_account_current_period", "period ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                });

            migrationBuilder.CreateTable(
                name: "account_current_dispute",
                schema: "bil",
                columns: table => new
                {
                    dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_ref = table.Column<string>(type: "text", nullable: false),
                    producer_code = table.Column<string>(type: "text", nullable: false),
                    period = table.Column<string>(type: "char(7)", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    work_activity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    opened_by = table.Column<string>(type: "text", nullable: false),
                    opened_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_account_current_dispute", x => x.dispute_id);
                    table.CheckConstraint("ck_account_current_dispute_period", "period ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                    table.CheckConstraint("ck_account_current_dispute_state", "state IN ('OPEN')");
                });

            migrationBuilder.CreateTable(
                name: "account_current_item",
                schema: "bil",
                columns: table => new
                {
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_number = table.Column<string>(type: "text", nullable: true),
                    collected_on = table.Column<DateOnly>(type: "date", nullable: true),
                    billed = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    collected = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_account_current_item", x => x.item_id);
                    table.CheckConstraint("ck_account_current_item_status", "status IN ('APPLIED', 'SUSPENSE')");
                    table.ForeignKey(
                        name: "fk_account_current_item_statement",
                        column: x => x.statement_id,
                        principalSchema: "bil",
                        principalTable: "account_current",
                        principalColumn: "statement_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "account_current_dispute_item",
                schema: "bil",
                columns: table => new
                {
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_account_current_dispute_item", x => x.item_id);
                    table.ForeignKey(
                        name: "fk_account_current_dispute_item_dispute",
                        column: x => x.dispute_id,
                        principalSchema: "bil",
                        principalTable: "account_current_dispute",
                        principalColumn: "dispute_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_account_current_key",
                schema: "bil",
                table: "account_current",
                columns: new[] { "legal_entity_id", "producer_code", "period", "currency" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_account_current_dispute_producer",
                schema: "bil",
                table: "account_current_dispute",
                columns: new[] { "legal_entity_id", "producer_code", "period" });

            migrationBuilder.CreateIndex(
                name: "ix_account_current_dispute_item_dispute",
                schema: "bil",
                table: "account_current_dispute_item",
                column: "dispute_id");

            migrationBuilder.CreateIndex(
                name: "ix_account_current_item_statement",
                schema: "bil",
                table: "account_current_item",
                column: "statement_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "account_current_dispute_item",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "account_current_item",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "account_current_dispute",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "account_current",
                schema: "bil");
        }
    }
}
