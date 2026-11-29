using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Compliance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AnnualReturnsEnfia : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "annual_return",
                schema: "cmp",
                columns: table => new
                {
                    return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "text", nullable: false),
                    return_type = table.Column<string>(type: "text", nullable: false),
                    reference_period = table.Column<string>(type: "text", nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    amended_from_id = table.Column<Guid>(type: "uuid", nullable: true),
                    submission_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    record_count = table.Column<int>(type: "integer", nullable: false),
                    control_totals = table.Column<string>(type: "jsonb", nullable: false),
                    file_name = table.Column<string>(type: "text", nullable: false),
                    file_hash = table.Column<string>(type: "text", nullable: false),
                    findings = table.Column<string>(type: "jsonb", nullable: false),
                    blocking_count = table.Column<int>(type: "integer", nullable: false),
                    warning_count = table.Column<int>(type: "integer", nullable: false),
                    validated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    rules_version = table.Column<string>(type: "text", nullable: false),
                    rules_legal_status = table.Column<string>(type: "text", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    participants = table.Column<string>(type: "jsonb", nullable: false),
                    approval_status = table.Column<string>(type: "text", nullable: false),
                    approval_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    content_hash = table.Column<string>(type: "text", nullable: true),
                    prepared_by = table.Column<string>(type: "text", nullable: false),
                    requested_by = table.Column<string>(type: "text", nullable: true),
                    approved_by = table.Column<string>(type: "text", nullable: true),
                    filing_channel = table.Column<string>(type: "text", nullable: true),
                    filed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    filer = table.Column<string>(type: "text", nullable: true),
                    filing_reference = table.Column<string>(type: "text", nullable: true),
                    receipt_outcome = table.Column<string>(type: "text", nullable: true),
                    receipt_reference = table.Column<string>(type: "text", nullable: true),
                    receipt_note = table.Column<string>(type: "text", nullable: true),
                    receipt_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_annual_return", x => x.return_id);
                    table.CheckConstraint("ck_annual_return_approval_status", "approval_status IN ('NONE','PENDING','APPROVED')");
                    table.CheckConstraint("ck_annual_return_legal_status", "rules_legal_status IN ('Settled','Unverified','PendingOpinion')");
                    table.CheckConstraint("ck_annual_return_status", "status IN ('DRAFT','READY','SUBMITTED','ACKNOWLEDGED','REJECTED','SUPERSEDED')");
                    table.CheckConstraint("ck_annual_return_version", "version >= 1 AND record_version >= 1 AND record_count >= 0");
                });

            migrationBuilder.CreateTable(
                name: "annual_return_history",
                schema: "cmp",
                columns: table => new
                {
                    history_id = table.Column<Guid>(type: "uuid", nullable: false),
                    return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    from_status = table.Column<string>(type: "text", nullable: true),
                    to_status = table.Column<string>(type: "text", nullable: true),
                    actor = table.Column<string>(type: "text", nullable: false),
                    at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    text = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_annual_return_history", x => x.history_id);
                    table.CheckConstraint("ck_annual_return_history_kind", "kind IN ('TRANSITION','COMMENT')");
                });

            migrationBuilder.CreateTable(
                name: "annual_return_line",
                schema: "cmp",
                columns: table => new
                {
                    line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    policy_number = table.Column<string>(type: "text", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_annual_return_line", x => x.line_id);
                });

            migrationBuilder.CreateTable(
                name: "enfia_confirmation",
                schema: "cmp",
                columns: table => new
                {
                    confirmation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference_year = table.Column<int>(type: "integer", nullable: false),
                    taxpayer_afm = table.Column<string>(type: "text", nullable: false),
                    property_id = table.Column<string>(type: "text", nullable: false),
                    declared_policy_number = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    proposal = table.Column<string>(type: "text", nullable: false),
                    proposal_reason = table.Column<string>(type: "text", nullable: true),
                    matched_policy_number = table.Column<string>(type: "text", nullable: true),
                    cover_days = table.Column<int>(type: "integer", nullable: true),
                    required_cover_days = table.Column<int>(type: "integer", nullable: true),
                    decision = table.Column<string>(type: "text", nullable: true),
                    decision_reason = table.Column<string>(type: "text", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    transmitted_by = table.Column<string>(type: "text", nullable: true),
                    transmitted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    transmission_channel = table.Column<string>(type: "text", nullable: true),
                    acknowledgement_reference = table.Column<string>(type: "text", nullable: true),
                    rules_legal_status = table.Column<string>(type: "text", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_enfia_confirmation", x => x.confirmation_id);
                    table.CheckConstraint("ck_enfia_decision", "decision IS NULL OR decision IN ('CONFIRM','DECLINE')");
                    table.CheckConstraint("ck_enfia_legal_status", "rules_legal_status IN ('Settled','Unverified','PendingOpinion')");
                    table.CheckConstraint("ck_enfia_proposal", "proposal IN ('NONE','CONFIRM','DECLINE')");
                    table.CheckConstraint("ck_enfia_status", "status IN ('IMPORTED','PROPOSED','DECIDED','TRANSMITTED')");
                });

            migrationBuilder.CreateIndex(
                name: "ux_annual_return_active",
                schema: "cmp",
                table: "annual_return",
                columns: new[] { "legal_entity_id", "return_type", "reference_period" },
                unique: true,
                filter: "status <> 'SUPERSEDED'");

            migrationBuilder.CreateIndex(
                name: "ux_annual_return_amended_from",
                schema: "cmp",
                table: "annual_return",
                column: "amended_from_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_annual_return_number",
                schema: "cmp",
                table: "annual_return",
                columns: new[] { "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_annual_return_history_return",
                schema: "cmp",
                table: "annual_return_history",
                columns: new[] { "return_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ux_annual_return_line_no",
                schema: "cmp",
                table: "annual_return_line",
                columns: new[] { "return_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_enfia_batch",
                schema: "cmp",
                table: "enfia_confirmation",
                columns: new[] { "legal_entity_id", "batch_id" });

            migrationBuilder.CreateIndex(
                name: "ux_enfia_request",
                schema: "cmp",
                table: "enfia_confirmation",
                columns: new[] { "legal_entity_id", "reference_year", "taxpayer_afm", "property_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "annual_return",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "annual_return_history",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "annual_return_line",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "enfia_confirmation",
                schema: "cmp");
        }
    }
}
