using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Billing.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CommissionPayments : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_commission_statement_state",
                schema: "bil",
                table: "commission_statement");

            migrationBuilder.AddColumn<DateTime>(
                name: "approved_at",
                schema: "bil",
                table: "commission_statement",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "approved_by",
                schema: "bil",
                table: "commission_statement",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "paid",
                schema: "bil",
                table: "commission_statement",
                type: "numeric(19,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "commission_payment",
                schema: "bil",
                columns: table => new
                {
                    commission_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disbursement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disbursement_number = table.Column<string>(type: "text", nullable: true),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    gross = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    offset_amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    net = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commission_payment", x => x.commission_payment_id);
                    table.CheckConstraint("ck_commission_payment_amounts", "net > 0 AND offset_amount >= 0 AND gross = net + offset_amount");
                    table.CheckConstraint("ck_commission_payment_currency", "currency ~ '^[A-Z]{3}$'");
                    table.ForeignKey(
                        name: "fk_commission_payment_statement",
                        column: x => x.statement_id,
                        principalSchema: "bil",
                        principalTable: "commission_statement",
                        principalColumn: "statement_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "commission_payment_line",
                schema: "bil",
                columns: table => new
                {
                    line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    commission_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commission_payment_line", x => x.line_id);
                    table.ForeignKey(
                        name: "fk_commission_payment_line_line",
                        column: x => x.line_id,
                        principalSchema: "bil",
                        principalTable: "commission_calculation",
                        principalColumn: "line_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_commission_payment_line_payment",
                        column: x => x.commission_payment_id,
                        principalSchema: "bil",
                        principalTable: "commission_payment",
                        principalColumn: "commission_payment_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_commission_statement_approval",
                schema: "bil",
                table: "commission_statement",
                sql: "(state = 'CALCULATED') OR (approved_by IS NOT NULL AND approved_at IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_commission_statement_paid",
                schema: "bil",
                table: "commission_statement",
                sql: "paid >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_commission_statement_state",
                schema: "bil",
                table: "commission_statement",
                sql: "state IN ('CALCULATED', 'APPROVED')");

            migrationBuilder.CreateIndex(
                name: "ix_commission_payment_statement",
                schema: "bil",
                table: "commission_payment",
                column: "statement_id");

            migrationBuilder.CreateIndex(
                name: "ux_commission_payment_disbursement",
                schema: "bil",
                table: "commission_payment",
                column: "disbursement_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_commission_payment_line_payment",
                schema: "bil",
                table: "commission_payment_line",
                column: "commission_payment_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "commission_payment_line",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "commission_payment",
                schema: "bil");

            migrationBuilder.DropCheckConstraint(
                name: "ck_commission_statement_approval",
                schema: "bil",
                table: "commission_statement");

            migrationBuilder.DropCheckConstraint(
                name: "ck_commission_statement_paid",
                schema: "bil",
                table: "commission_statement");

            migrationBuilder.DropCheckConstraint(
                name: "ck_commission_statement_state",
                schema: "bil",
                table: "commission_statement");

            migrationBuilder.DropColumn(
                name: "approved_at",
                schema: "bil",
                table: "commission_statement");

            migrationBuilder.DropColumn(
                name: "approved_by",
                schema: "bil",
                table: "commission_statement");

            migrationBuilder.DropColumn(
                name: "paid",
                schema: "bil",
                table: "commission_statement");

            migrationBuilder.AddCheckConstraint(
                name: "ck_commission_statement_state",
                schema: "bil",
                table: "commission_statement",
                sql: "state IN ('CALCULATED')");
        }
    }
}
