using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Billing.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CommissionCalculation : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "commission_statement",
                schema: "bil",
                columns: table => new
                {
                    statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    producer_code = table.Column<string>(type: "text", nullable: false),
                    period = table.Column<string>(type: "char(7)", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    earned = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    clawed_back = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    commission = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    calculated_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commission_statement", x => x.statement_id);
                    table.CheckConstraint("ck_commission_statement_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_commission_statement_period", "period ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                    table.CheckConstraint("ck_commission_statement_state", "state IN ('CALCULATED')");
                    table.CheckConstraint("ck_commission_statement_total", "commission = earned - clawed_back AND earned >= 0 AND clawed_back >= 0");
                });

            migrationBuilder.CreateTable(
                name: "commission_calculation",
                schema: "bil",
                columns: table => new
                {
                    line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    producer_code = table.Column<string>(type: "text", nullable: false),
                    period = table.Column<string>(type: "char(7)", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_number = table.Column<string>(type: "text", nullable: true),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    @base = table.Column<decimal>(name: "base", type: "numeric(19,4)", nullable: false),
                    share_pct = table.Column<decimal>(type: "numeric(9,4)", nullable: false),
                    rate_pct = table.Column<decimal>(type: "numeric(9,4)", nullable: false),
                    commission = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                    agreement_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    explanation = table.Column<string>(type: "text", nullable: false),
                    calculated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    calculated_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commission_calculation", x => x.line_id);
                    table.CheckConstraint("ck_commission_calculation_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_commission_calculation_kind", "kind IN ('COMMISSION', 'CLAWBACK')");
                    table.CheckConstraint("ck_commission_calculation_rate", "rate_pct >= 0 AND share_pct >= 0");
                    table.CheckConstraint("ck_commission_calculation_sign", "(kind = 'COMMISSION' AND commission >= 0) OR (kind = 'CLAWBACK' AND commission <= 0)");
                    table.ForeignKey(
                        name: "fk_commission_calculation_statement",
                        column: x => x.statement_id,
                        principalSchema: "bil",
                        principalTable: "commission_statement",
                        principalColumn: "statement_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "commission_dispute",
                schema: "bil",
                columns: table => new
                {
                    dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    opened_by = table.Column<string>(type: "text", nullable: false),
                    opened_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commission_dispute", x => x.dispute_id);
                    table.CheckConstraint("ck_commission_dispute_state", "state IN ('OPEN')");
                    table.ForeignKey(
                        name: "fk_commission_dispute_statement",
                        column: x => x.statement_id,
                        principalSchema: "bil",
                        principalTable: "commission_statement",
                        principalColumn: "statement_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "commission_dispute_line",
                schema: "bil",
                columns: table => new
                {
                    line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commission_dispute_line", x => x.line_id);
                    table.ForeignKey(
                        name: "fk_commission_dispute_line_dispute",
                        column: x => x.dispute_id,
                        principalSchema: "bil",
                        principalTable: "commission_dispute",
                        principalColumn: "dispute_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_commission_dispute_line_line",
                        column: x => x.line_id,
                        principalSchema: "bil",
                        principalTable: "commission_calculation",
                        principalColumn: "line_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_commission_calculation_statement",
                schema: "bil",
                table: "commission_calculation",
                column: "statement_id");

            migrationBuilder.CreateIndex(
                name: "ix_commission_calculation_statement_key",
                schema: "bil",
                table: "commission_calculation",
                columns: new[] { "legal_entity_id", "producer_code", "period", "currency" });

            migrationBuilder.CreateIndex(
                name: "ux_commission_calculation_source",
                schema: "bil",
                table: "commission_calculation",
                columns: new[] { "legal_entity_id", "kind", "source_id", "producer_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_commission_dispute_statement",
                schema: "bil",
                table: "commission_dispute",
                column: "statement_id");

            migrationBuilder.CreateIndex(
                name: "ix_commission_dispute_line_dispute",
                schema: "bil",
                table: "commission_dispute_line",
                column: "dispute_id");

            migrationBuilder.CreateIndex(
                name: "ux_commission_statement_key",
                schema: "bil",
                table: "commission_statement",
                columns: new[] { "legal_entity_id", "producer_code", "period", "currency" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "commission_dispute_line",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "commission_dispute",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "commission_calculation",
                schema: "bil");

            migrationBuilder.DropTable(
                name: "commission_statement",
                schema: "bil");
        }
    }
}
