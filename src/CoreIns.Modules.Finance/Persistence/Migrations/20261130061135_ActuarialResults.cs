using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Finance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ActuarialResults : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "actuarial_extract",
                schema: "fin",
                columns: table => new
                {
                    extract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    valuation_date = table.Column<DateOnly>(type: "date", nullable: false),
                    sequence_no = table.Column<int>(type: "integer", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    lrc_balance = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    lic_balance = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    policy_row_count = table.Column<int>(type: "integer", nullable: false),
                    claim_row_count = table.Column<int>(type: "integer", nullable: false),
                    policy_net = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    claim_net = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    policy_file_name = table.Column<string>(type: "text", nullable: false),
                    policy_sha256 = table.Column<string>(type: "char(64)", nullable: false),
                    policy_content = table.Column<string>(type: "text", nullable: false),
                    claim_file_name = table.Column<string>(type: "text", nullable: false),
                    claim_sha256 = table.Column<string>(type: "char(64)", nullable: false),
                    claim_content = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "char(64)", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_actuarial_extract", x => x.extract_id);
                    table.CheckConstraint("ck_actuarial_extract_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                });

            migrationBuilder.CreateTable(
                name: "actuarial_result_set",
                schema: "fin",
                columns: table => new
                {
                    result_set_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    valuation_date = table.Column<DateOnly>(type: "date", nullable: false),
                    period_code = table.Column<string>(type: "text", nullable: false),
                    book = table.Column<string>(type: "text", nullable: false),
                    extract_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    ibnr_total = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    lic_adjustment_total = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    lrc_balance = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    lic_balance = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    findings = table.Column<string>(type: "jsonb", nullable: false),
                    content_hash = table.Column<string>(type: "char(64)", nullable: false),
                    submitted_by = table.Column<string>(type: "text", nullable: false),
                    submitted_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    approval_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    decision_reason = table.Column<string>(type: "text", nullable: true),
                    posted_journal_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_actuarial_result_set", x => x.result_set_id);
                    table.CheckConstraint("ck_actuarial_result_set_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_actuarial_result_set_period", "period_code ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                    table.CheckConstraint("ck_actuarial_result_set_status", "status IN ('INVALID','VALIDATED','POSTED','REJECTED')");
                });

            migrationBuilder.CreateTable(
                name: "actuarial_result_line",
                schema: "fin",
                columns: table => new
                {
                    result_set_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    measure = table.Column<string>(type: "text", nullable: false),
                    group_code = table.Column<string>(type: "text", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(19,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_actuarial_result_line", x => new { x.result_set_id, x.line_no });
                    table.CheckConstraint("ck_actuarial_result_line_measure", "measure IN ('IBNR','LIC_ADJUSTMENT')");
                    table.ForeignKey(
                        name: "fk_actuarial_result_line_set",
                        column: x => x.result_set_id,
                        principalSchema: "fin",
                        principalTable: "actuarial_result_set",
                        principalColumn: "result_set_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_actuarial_extract_sequence",
                schema: "fin",
                table: "actuarial_extract",
                columns: new[] { "legal_entity_id", "valuation_date", "sequence_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_actuarial_result_set_posted_run",
                schema: "fin",
                table: "actuarial_result_set",
                columns: new[] { "legal_entity_id", "run_id" },
                unique: true,
                filter: "status = 'POSTED'");

            migrationBuilder.Sql(ActuarialAccounts.AddAccounts);
            migrationBuilder.Sql(ActuarialAccounts.Triggers);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ActuarialAccounts.DropTriggers);
            migrationBuilder.Sql(ActuarialAccounts.RemoveAccounts);

            migrationBuilder.DropTable(
                name: "actuarial_extract",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "actuarial_result_line",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "actuarial_result_set",
                schema: "fin");
        }
    }
}
