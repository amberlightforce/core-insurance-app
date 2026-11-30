using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Data.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DataActuarialSupply : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "actuarial_input_set",
                schema: "dat",
                columns: table => new
                {
                    input_set_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity = table.Column<string>(type: "text", nullable: false),
                    valuation_date = table.Column<DateOnly>(type: "date", nullable: false),
                    model_version = table.Column<string>(type: "text", nullable: false),
                    model_id = table.Column<Guid>(type: "uuid", nullable: false),
                    extract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_row_count = table.Column<int>(type: "integer", nullable: false),
                    claim_row_count = table.Column<int>(type: "integer", nullable: false),
                    policy_sha256 = table.Column<string>(type: "text", nullable: false),
                    claim_sha256 = table.Column<string>(type: "text", nullable: false),
                    lrc_balance = table.Column<decimal>(type: "numeric(20,2)", nullable: false),
                    lic_balance = table.Column<decimal>(type: "numeric(20,2)", nullable: false),
                    attestation = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_actuarial_input_set", x => x.input_set_id);
                });

            migrationBuilder.CreateTable(
                name: "scr_result_set",
                schema: "dat",
                columns: table => new
                {
                    result_set_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity = table.Column<string>(type: "text", nullable: false),
                    period = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    data_points = table.Column<string>(type: "jsonb", nullable: false),
                    findings = table.Column<string>(type: "jsonb", nullable: false),
                    file_sha256 = table.Column<string>(type: "text", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    preparer_attestation = table.Column<string>(type: "text", nullable: false),
                    prepared_by = table.Column<string>(type: "text", nullable: false),
                    prepared_on_behalf_of = table.Column<string>(type: "text", nullable: true),
                    submitted_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    accepted_by = table.Column<string>(type: "text", nullable: true),
                    accepted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    accept_comment = table.Column<string>(type: "text", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scr_result_set", x => x.result_set_id);
                    table.CheckConstraint("ck_scr_result_set_status", "status IN ('SUBMITTED','INCOMPLETE','ACCEPTED')");
                });

            migrationBuilder.CreateTable(
                name: "actuarial_run",
                schema: "dat",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    input_set_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity = table.Column<string>(type: "text", nullable: false),
                    valuation_date = table.Column<DateOnly>(type: "date", nullable: false),
                    model_version = table.Column<string>(type: "text", nullable: false),
                    extract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    fin_result_set_id = table.Column<Guid>(type: "uuid", nullable: true),
                    run_attestation = table.Column<string>(type: "text", nullable: false),
                    result_attestation = table.Column<string>(type: "text", nullable: true),
                    supersede_reason = table.Column<string>(type: "text", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_actuarial_run", x => x.run_id);
                    table.CheckConstraint("ck_actuarial_run_status", "status IN ('OPEN','RESULT_INVALID','RESULT_SUBMITTED','SUPERSEDED')");
                    table.ForeignKey(
                        name: "fk_actuarial_run_input_set",
                        column: x => x.input_set_id,
                        principalSchema: "dat",
                        principalTable: "actuarial_input_set",
                        principalColumn: "input_set_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_actuarial_input_set_entity_date",
                schema: "dat",
                table: "actuarial_input_set",
                columns: new[] { "legal_entity", "valuation_date" });

            migrationBuilder.CreateIndex(
                name: "IX_actuarial_run_input_set_id",
                schema: "dat",
                table: "actuarial_run",
                column: "input_set_id");

            migrationBuilder.CreateIndex(
                name: "ux_actuarial_run_open_date",
                schema: "dat",
                table: "actuarial_run",
                columns: new[] { "legal_entity", "valuation_date" },
                unique: true,
                filter: "status <> 'SUPERSEDED'");

            migrationBuilder.CreateIndex(
                name: "ix_scr_result_set_entity_period",
                schema: "dat",
                table: "scr_result_set",
                columns: new[] { "legal_entity", "period", "submitted_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "actuarial_run",
                schema: "dat");

            migrationBuilder.DropTable(
                name: "scr_result_set",
                schema: "dat");

            migrationBuilder.DropTable(
                name: "actuarial_input_set",
                schema: "dat");
        }
    }
}
