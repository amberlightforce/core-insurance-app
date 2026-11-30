using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Claims.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FraudScore : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "fraud_score",
                schema: "clm",
                columns: table => new
                {
                    score_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_version = table.Column<string>(type: "text", nullable: false),
                    rule_hash = table.Column<string>(type: "text", nullable: false),
                    score = table.Column<int>(type: "integer", nullable: false),
                    threshold = table.Column<int>(type: "integer", nullable: false),
                    band = table.Column<string>(type: "text", nullable: false),
                    threshold_exceeded = table.Column<bool>(type: "boolean", nullable: false),
                    indicators = table.Column<string>(type: "jsonb", nullable: false),
                    siu_case_id = table.Column<Guid>(type: "uuid", nullable: true),
                    siu_activity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    siu_status = table.Column<string>(type: "text", nullable: true),
                    scored_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fraud_score", x => x.score_id);
                    table.CheckConstraint("ck_fraud_score_band", "band IN ('LOW', 'MEDIUM', 'HIGH')");
                    table.CheckConstraint("ck_fraud_score_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_fraud_score_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_fraud_score_siu_case", "(siu_status IS NULL) = (siu_case_id IS NULL)");
                    table.CheckConstraint("ck_fraud_score_siu_status", "siu_status IS NULL OR siu_status IN ('OPEN', 'RELEASED')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_fraud_score_claim",
                schema: "clm",
                table: "fraud_score",
                columns: new[] { "legal_entity_id", "claim_id", "scored_at" });

            migrationBuilder.CreateIndex(
                name: "ux_fraud_score_siu_open",
                schema: "clm",
                table: "fraud_score",
                columns: new[] { "legal_entity_id", "claim_id" },
                unique: true,
                filter: "siu_status = 'OPEN'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "fraud_score",
                schema: "clm");
        }
    }
}
