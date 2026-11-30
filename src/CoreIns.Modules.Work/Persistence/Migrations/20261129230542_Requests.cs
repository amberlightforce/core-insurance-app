using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Work.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Requests : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "request",
                schema: "wrk",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    request_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    requester_realm = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    requester_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    object_module = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    object_type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    object_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    activity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    activity_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    queue_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    sla_policy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    target_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    answered_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    closed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    final_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    close_reason = table.Column<string>(type: "text", nullable: true),
                    complaint_id = table.Column<Guid>(type: "uuid", nullable: true),
                    complaint_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_request", x => x.request_id);
                    table.CheckConstraint("ck_request_final", "(status IN ('WITHDRAWN', 'CLOSED', 'CONVERTED')) = (closed_at IS NOT NULL)");
                    table.CheckConstraint("ck_request_final_status", "final_status IS NULL OR final_status IN ('CLOSED', 'WITHDRAWN', 'REJECTED')");
                    table.CheckConstraint("ck_request_status", "status IN ('OPEN', 'INFO_REQUESTED', 'ANSWERED', 'WITHDRAWN', 'CLOSED', 'CONVERTED')");
                });

            migrationBuilder.CreateTable(
                name: "request_message",
                schema: "wrk",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    author = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_request_message", x => x.message_id);
                    table.CheckConstraint("ck_request_message_kind", "kind IN ('SUBMITTED', 'REPLY', 'INFO_REQUEST', 'INFO_PROVIDED')");
                    table.ForeignKey(
                        name: "fk_request_message_request",
                        column: x => x.request_id,
                        principalSchema: "wrk",
                        principalTable: "request",
                        principalColumn: "request_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_request_activity",
                schema: "wrk",
                table: "request",
                column: "activity_id");

            migrationBuilder.CreateIndex(
                name: "ix_request_object",
                schema: "wrk",
                table: "request",
                columns: new[] { "legal_entity_id", "object_module", "object_type", "object_id" });

            migrationBuilder.CreateIndex(
                name: "ix_request_status",
                schema: "wrk",
                table: "request",
                columns: new[] { "legal_entity_id", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_request_number",
                schema: "wrk",
                table: "request",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_request_message_request",
                schema: "wrk",
                table: "request_message",
                columns: new[] { "request_id", "at" });

            migrationBuilder.Sql("""
                INSERT INTO wrk.queue (code, title, roles) VALUES
                ('REQUESTS', 'Back-office requests', 'Staff.Underwriter,Staff.UnderwritingManager,Staff.Billing,Staff.BillingManager,Staff.ClaimsHandler,Staff.ClaimsManager,Staff.ComplianceOfficer,Platform.Admin')
                ON CONFLICT (code) DO NOTHING;
                """);
            migrationBuilder.Sql("""
                INSERT INTO wrk.activity_pattern (code, version, title, category, priority, queue_code, sla_policy, target_minutes, escalation_minutes, gate_blocking, raising_modules, active) VALUES
                ('WRK-REQ-HANDLE', '1', 'Handle a back-office request', 'REVIEW', 'NORMAL', 'REQUESTS', 'WRK-SLA-REQUEST', 2880, 4320, false, 'WRK', true)
                ON CONFLICT (code) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM wrk.activity_pattern WHERE code = 'WRK-REQ-HANDLE';");
            migrationBuilder.Sql("DELETE FROM wrk.queue WHERE code = 'REQUESTS';");
            migrationBuilder.DropTable(
                name: "request_message",
                schema: "wrk");

            migrationBuilder.DropTable(
                name: "request",
                schema: "wrk");
        }
    }
}
