using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Underwriting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExternalReportsInspections : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "external_report",
                schema: "uw",
                columns: table => new
                {
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_type = table.Column<string>(type: "text", nullable: false),
                    subject_ref = table.Column<string>(type: "text", nullable: false),
                    provider_code = table.Column<string>(type: "text", nullable: false),
                    consent_ref = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    reordered_from = table.Column<Guid>(type: "uuid", nullable: true),
                    superseded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    ordered_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    ordered_by = table.Column<string>(type: "text", nullable: false),
                    delivered_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    expiry = table.Column<DateOnly>(type: "date", nullable: true),
                    result = table.Column<string>(type: "jsonb", nullable: true),
                    failure_reason = table.Column<string>(type: "text", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    cancelled_by = table.Column<string>(type: "text", nullable: true),
                    cancel_reason = table.Column<string>(type: "text", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_external_report", x => x.report_id);
                    table.CheckConstraint("ck_external_report_attempt", "attempt >= 1");
                    table.CheckConstraint("ck_external_report_status", "status IN ('Ordered', 'Delivered', 'Failed', 'Cancelled')");
                });

            migrationBuilder.CreateTable(
                name: "inspection",
                schema: "uw",
                columns: table => new
                {
                    inspection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    inspection_type = table.Column<string>(type: "text", nullable: false),
                    inspector = table.Column<string>(type: "text", nullable: true),
                    scheduled_date = table.Column<DateOnly>(type: "date", nullable: true),
                    instructions = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    condition_rating_code = table.Column<string>(type: "text", nullable: true),
                    result_ref = table.Column<string>(type: "text", nullable: true),
                    findings = table.Column<string>(type: "text", nullable: true),
                    inspected_on = table.Column<DateOnly>(type: "date", nullable: true),
                    result_submitted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    result_submitted_by = table.Column<string>(type: "text", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    completed_by = table.Column<string>(type: "text", nullable: true),
                    completion_note = table.Column<string>(type: "text", nullable: true),
                    ordered_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    ordered_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inspection", x => x.inspection_id);
                    table.CheckConstraint("ck_inspection_status", "status IN ('Ordered', 'ResultSubmitted', 'Completed')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_external_report_job",
                schema: "uw",
                table: "external_report",
                columns: new[] { "legal_entity_id", "job_id", "ordered_at" });

            migrationBuilder.CreateIndex(
                name: "ix_external_report_register",
                schema: "uw",
                table: "external_report",
                columns: new[] { "legal_entity_id", "ordered_at", "report_id" });

            migrationBuilder.CreateIndex(
                name: "ux_external_report_reorder",
                schema: "uw",
                table: "external_report",
                column: "reordered_from",
                unique: true,
                filter: "reordered_from IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_inspection_job",
                schema: "uw",
                table: "inspection",
                columns: new[] { "legal_entity_id", "job_id", "ordered_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "external_report",
                schema: "uw");

            migrationBuilder.DropTable(
                name: "inspection",
                schema: "uw");
        }
    }
}
