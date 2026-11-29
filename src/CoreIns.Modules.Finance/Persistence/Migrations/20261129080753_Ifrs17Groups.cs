using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Finance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Ifrs17Groups : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ifrs17_group",
                schema: "fin",
                columns: table => new
                {
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_code = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    portfolio = table.Column<string>(type: "text", nullable: false),
                    cohort = table.Column<string>(type: "text", nullable: false),
                    profitability_group = table.Column<string>(type: "text", nullable: false),
                    model = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    paa_eligible = table.Column<bool>(type: "boolean", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    coverage_start = table.Column<DateOnly>(type: "date", nullable: true),
                    coverage_end = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ifrs17_group", x => x.group_id);
                    table.CheckConstraint("ck_ifrs17_group_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_ifrs17_group_kind", "kind IN ('ISSUED','REINSURANCE_HELD')");
                    table.CheckConstraint("ck_ifrs17_group_model", "model IN ('PAA','GMM_REQUIRED')");
                    table.CheckConstraint("ck_ifrs17_group_profitability", "profitability_group IN ('ONEROUS','NO_SIGNIFICANT_POSSIBILITY','REMAINING')");
                    table.CheckConstraint("ck_ifrs17_group_state", "state IN ('OPEN','CLOSED_TO_NEW_CONTRACTS','RUN_OFF','DERECOGNISED')");
                });

            migrationBuilder.CreateTable(
                name: "ifrs17_assignment",
                schema: "fin",
                columns: table => new
                {
                    assignment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_kind = table.Column<string>(type: "text", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    entry_kind = table.Column<string>(type: "text", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recognition_date = table.Column<DateOnly>(type: "date", nullable: false),
                    rule_id = table.Column<string>(type: "text", nullable: false),
                    decision_table_version = table.Column<string>(type: "text", nullable: false),
                    correction_reason = table.Column<string>(type: "text", nullable: true),
                    correction_evidence = table.Column<string>(type: "text", nullable: true),
                    recorded_by = table.Column<string>(type: "text", nullable: true),
                    import_batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ifrs17_assignment", x => x.assignment_id);
                    table.CheckConstraint("ck_ifrs17_assignment_entry", "entry_kind IN ('ASSIGNMENT','REVERSAL')");
                    table.CheckConstraint("ck_ifrs17_assignment_subject", "subject_kind IN ('TERM','RI_CONTRACT')");
                    table.CheckConstraint("ck_ifrs17_assignment_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_ifrs17_assignment_group",
                        column: x => x.group_id,
                        principalSchema: "fin",
                        principalTable: "ifrs17_group",
                        principalColumn: "group_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ifrs17_assignment_batch",
                schema: "fin",
                table: "ifrs17_assignment",
                column: "import_batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_ifrs17_assignment_group",
                schema: "fin",
                table: "ifrs17_assignment",
                column: "group_id");

            migrationBuilder.CreateIndex(
                name: "ux_ifrs17_assignment_version",
                schema: "fin",
                table: "ifrs17_assignment",
                columns: new[] { "legal_entity_id", "subject_kind", "subject_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_ifrs17_group_code",
                schema: "fin",
                table: "ifrs17_group",
                columns: new[] { "legal_entity_id", "group_code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ifrs17_assignment",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "ifrs17_group",
                schema: "fin");
        }
    }
}
