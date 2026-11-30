using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Claims.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SiuConclusion : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_fraud_score_siu_status",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.AddColumn<DateTime>(
                name: "concluded_at",
                schema: "clm",
                table: "fraud_score",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "concluded_by",
                schema: "clm",
                table: "fraud_score",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "conclusion_reason_encrypted",
                schema: "clm",
                table: "fraud_score",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "siu_outcome",
                schema: "clm",
                table: "fraud_score",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_fraud_score_siu_concluded",
                schema: "clm",
                table: "fraud_score",
                sql: "(siu_status IN ('RELEASED', 'CONFIRMED')) = (siu_outcome IS NOT NULL AND concluded_at IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fraud_score_siu_outcome",
                schema: "clm",
                table: "fraud_score",
                sql: "siu_outcome IS NULL OR siu_outcome IN ('NO_FRAUD', 'INCONCLUSIVE', 'FRAUD_CONFIRMED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fraud_score_siu_status",
                schema: "clm",
                table: "fraud_score",
                sql: "siu_status IS NULL OR siu_status IN ('OPEN', 'RELEASED', 'CONFIRMED')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_fraud_score_siu_concluded",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.DropCheckConstraint(
                name: "ck_fraud_score_siu_outcome",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.DropCheckConstraint(
                name: "ck_fraud_score_siu_status",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.DropColumn(
                name: "concluded_at",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.DropColumn(
                name: "concluded_by",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.DropColumn(
                name: "conclusion_reason_encrypted",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.DropColumn(
                name: "siu_outcome",
                schema: "clm",
                table: "fraud_score");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fraud_score_siu_status",
                schema: "clm",
                table: "fraud_score",
                sql: "siu_status IS NULL OR siu_status IN ('OPEN', 'RELEASED')");
        }
    }
}
