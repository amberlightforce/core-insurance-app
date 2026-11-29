using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Compliance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BureauFacts : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bureau_fact",
                schema: "cmp",
                columns: table => new
                {
                    fact_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_number = table.Column<string>(type: "text", nullable: false),
                    plate = table.Column<string>(type: "text", nullable: false),
                    fact_type = table.Column<string>(type: "text", nullable: false),
                    cover_start = table.Column<DateOnly>(type: "date", nullable: false),
                    cover_end = table.Column<DateOnly>(type: "date", nullable: true),
                    source_key = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    transport = table.Column<string>(type: "text", nullable: true),
                    bureau_ref = table.Column<string>(type: "text", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    recorded_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    reported_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    acknowledged_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    manual_file_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bureau_fact", x => x.fact_id);
                    table.CheckConstraint("ck_bureau_fact_status", "status IN ('PENDING','ACKNOWLEDGED','REJECTED','MANUAL_FILE','NOT_REQUIRED')");
                    table.CheckConstraint("ck_bureau_fact_type", "fact_type IN ('INSURED','CHANGED','CANCELLED')");
                });

            migrationBuilder.CreateTable(
                name: "bureau_manual_file",
                schema: "cmp",
                columns: table => new
                {
                    file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_number = table.Column<string>(type: "text", nullable: false),
                    layout = table.Column<string>(type: "text", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "text", nullable: false),
                    fact_count = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    generated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    generated_by = table.Column<string>(type: "text", nullable: false),
                    responded_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    response_summary = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bureau_manual_file", x => x.file_id);
                    table.CheckConstraint("ck_bureau_manual_file_status", "status IN ('GENERATED','RESPONDED')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_bureau_fact_manual_file",
                schema: "cmp",
                table: "bureau_fact",
                column: "manual_file_id");

            migrationBuilder.CreateIndex(
                name: "ix_bureau_fact_plate",
                schema: "cmp",
                table: "bureau_fact",
                columns: new[] { "legal_entity_id", "plate" });

            migrationBuilder.CreateIndex(
                name: "ix_bureau_fact_policy",
                schema: "cmp",
                table: "bureau_fact",
                columns: new[] { "legal_entity_id", "policy_id" });

            migrationBuilder.CreateIndex(
                name: "ux_bureau_fact_source",
                schema: "cmp",
                table: "bureau_fact",
                columns: new[] { "legal_entity_id", "source_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_bureau_manual_file_number",
                schema: "cmp",
                table: "bureau_manual_file",
                columns: new[] { "legal_entity_id", "file_number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bureau_fact",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "bureau_manual_file",
                schema: "cmp");
        }
    }
}
