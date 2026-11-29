using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Underwriting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RenewalFindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The issue type of the renewal-only referral rule of UW-MOTOR-GR-R (BO-UW-13).
            migrationBuilder.Sql(
                """
                INSERT INTO uw.issue_type (code, name_el, name_en, severity, default_lane, blocking_point, active, record_version, updated_at, updated_by) VALUES
                 ('RENEWAL_CLAIMS_REFERRAL', 'Παραπομπή ζημιών στην ανανέωση', 'Renewal claims referral', 'REFER', 'ASSISTED', 'PRE_BIND', true, 1, now(), 'system')
                ON CONFLICT DO NOTHING;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_rule_set_version_checkpoint",
                schema: "uw",
                table: "rule_set_version");

            migrationBuilder.AddColumn<Guid>(
                name: "carried_from_issue_id",
                schema: "uw",
                table: "issue",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "carry_fingerprint",
                schema: "uw",
                table: "issue",
                type: "char(64)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "disclosure_finding",
                schema: "uw",
                columns: table => new
                {
                    finding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: true),
                    evidence = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    decision = table.Column<string>(type: "text", nullable: true),
                    decision_reason = table.Column<string>(type: "text", nullable: true),
                    premium_charged = table.Column<decimal>(type: "numeric(19,4)", nullable: true),
                    premium_due = table.Column<decimal>(type: "numeric(19,4)", nullable: true),
                    reduction_factor = table.Column<decimal>(type: "numeric(8,6)", nullable: true),
                    recorded_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    recorded_by = table.Column<string>(type: "text", nullable: false),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_disclosure_finding", x => x.finding_id);
                    table.CheckConstraint("ck_disclosure_finding_decision", "decision IS NULL OR decision IN ('NO_ACTION', 'PREMIUM_ADJUSTMENT', 'PROPORTIONAL_REDUCTION', 'RESCIND_COVER')");
                    table.CheckConstraint("ck_disclosure_finding_factor", "reduction_factor IS NULL OR (reduction_factor > 0 AND reduction_factor <= 1)");
                    table.CheckConstraint("ck_disclosure_finding_kind", "kind IN ('NON_DISCLOSURE', 'AGGRAVATION')");
                    table.CheckConstraint("ck_disclosure_finding_status", "status IN ('Recorded', 'Decided')");
                    table.CheckConstraint("ck_disclosure_finding_subject", "term_id IS NOT NULL OR claim_id IS NOT NULL");
                });

            migrationBuilder.CreateTable(
                name: "renewal_direction",
                schema: "uw",
                columns: table => new
                {
                    direction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "text", nullable: false),
                    reason_code = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    changes = table.Column<string>(type: "jsonb", nullable: false),
                    term_end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    late_notice_acknowledged = table.Column<bool>(type: "boolean", nullable: false),
                    set_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    set_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_renewal_direction", x => x.direction_id);
                    table.CheckConstraint("ck_renewal_direction_direction", "direction IN ('RENEW', 'RENEW_WITH_CONDITIONS', 'NON_RENEW')");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_rule_set_version_checkpoint",
                schema: "uw",
                table: "rule_set_version",
                sql: "checkpoint IN ('PRE_QUOTE', 'PRE_BIND', 'RENEWAL')");

            migrationBuilder.CreateIndex(
                name: "ix_disclosure_finding_claim",
                schema: "uw",
                table: "disclosure_finding",
                columns: new[] { "legal_entity_id", "claim_id" });

            migrationBuilder.CreateIndex(
                name: "ix_disclosure_finding_term",
                schema: "uw",
                table: "disclosure_finding",
                columns: new[] { "legal_entity_id", "term_id" });

            migrationBuilder.CreateIndex(
                name: "ux_renewal_direction_term",
                schema: "uw",
                table: "renewal_direction",
                columns: new[] { "legal_entity_id", "term_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "disclosure_finding",
                schema: "uw");

            migrationBuilder.DropTable(
                name: "renewal_direction",
                schema: "uw");

            migrationBuilder.DropCheckConstraint(
                name: "ck_rule_set_version_checkpoint",
                schema: "uw",
                table: "rule_set_version");

            migrationBuilder.DropColumn(
                name: "carried_from_issue_id",
                schema: "uw",
                table: "issue");

            migrationBuilder.DropColumn(
                name: "carry_fingerprint",
                schema: "uw",
                table: "issue");

            migrationBuilder.AddCheckConstraint(
                name: "ck_rule_set_version_checkpoint",
                schema: "uw",
                table: "rule_set_version",
                sql: "checkpoint IN ('PRE_QUOTE', 'PRE_BIND')");
        }
    }
}
