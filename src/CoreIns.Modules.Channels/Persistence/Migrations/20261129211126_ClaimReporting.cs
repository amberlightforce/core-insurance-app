using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Channels.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClaimReporting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "claim_payee_proposal",
                schema: "chn",
                columns: table => new
                {
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_number = table.Column<string>(type: "text", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relationship = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_claim_payee_proposal", x => x.proposal_id);
                    table.CheckConstraint("ck_claim_payee_proposal_relationship", "relationship IN ('CLAIMANT', 'REPAIRER', 'OTHER')");
                    table.CheckConstraint("ck_claim_payee_proposal_status", "status IN ('PROPOSED')");
                });

            migrationBuilder.CreateTable(
                name: "claim_report",
                schema: "chn",
                columns: table => new
                {
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_number = table.Column<string>(type: "text", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: true),
                    producer_code = table.Column<string>(type: "text", nullable: true),
                    channel = table.Column<string>(type: "text", nullable: false),
                    reported_by = table.Column<string>(type: "text", nullable: false),
                    reported_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_claim_report", x => x.report_id);
                    table.CheckConstraint("ck_claim_report_reporter", "party_id IS NOT NULL OR producer_code IS NOT NULL");
                });

            migrationBuilder.CreateIndex(
                name: "ix_claim_payee_proposal_claim",
                schema: "chn",
                table: "claim_payee_proposal",
                columns: new[] { "legal_entity_id", "claim_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_claim_report_party",
                schema: "chn",
                table: "claim_report",
                columns: new[] { "legal_entity_id", "party_id", "reported_at" });

            migrationBuilder.CreateIndex(
                name: "ux_claim_report_claim",
                schema: "chn",
                table: "claim_report",
                columns: new[] { "legal_entity_id", "claim_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "claim_payee_proposal",
                schema: "chn");

            migrationBuilder.DropTable(
                name: "claim_report",
                schema: "chn");
        }
    }
}
