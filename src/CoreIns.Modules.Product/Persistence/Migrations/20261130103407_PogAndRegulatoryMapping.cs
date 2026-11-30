using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Product.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PogAndRegulatoryMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pog",
                schema: "pfc",
                columns: table => new
                {
                    pog_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    target_market = table.Column<string>(type: "jsonb", nullable: false),
                    negative_target_market = table.Column<string>(type: "jsonb", nullable: false),
                    distribution_strategy = table.Column<string>(type: "text", nullable: false),
                    review_cadence_months = table.Column<int>(type: "integer", nullable: false),
                    last_reviewed_on = table.Column<DateOnly>(type: "date", nullable: true),
                    next_review_due = table.Column<DateOnly>(type: "date", nullable: false),
                    alert_raised_for = table.Column<DateOnly>(type: "date", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pog", x => x.pog_id);
                    table.CheckConstraint("ck_pog_cadence", "review_cadence_months BETWEEN 1 AND 60");
                    table.CheckConstraint("ck_pog_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_pog_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_pog_status", "status IN ('DRAFT', 'ACTIVE', 'RETIRED')");
                    table.ForeignKey(
                        name: "fk_pog_product",
                        column: x => x.product_id,
                        principalSchema: "pfc",
                        principalTable: "product",
                        principalColumn: "product_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "regulatory_mapping",
                schema: "pfc",
                columns: table => new
                {
                    mapping_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    product_code = table.Column<string>(type: "text", nullable: false),
                    coverage_code = table.Column<string>(type: "text", nullable: false),
                    regime = table.Column<string>(type: "text", nullable: false),
                    code_list = table.Column<string>(type: "text", nullable: false),
                    taxonomy_version = table.Column<string>(type: "text", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_regulatory_mapping", x => x.mapping_id);
                    table.CheckConstraint("ck_regulatory_mapping_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_regulatory_mapping_status", "legal_status IN ('Settled', 'PendingOpinion', 'Unverified')");
                });

            migrationBuilder.CreateTable(
                name: "pog_review",
                schema: "pfc",
                columns: table => new
                {
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pog_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_on = table.Column<DateOnly>(type: "date", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    notes = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pog_review", x => x.review_id);
                    table.CheckConstraint("ck_pog_review_outcome", "outcome IN ('CONFIRMED', 'CHANGES_REQUIRED')");
                    table.ForeignKey(
                        name: "fk_pog_review_pog",
                        column: x => x.pog_id,
                        principalSchema: "pfc",
                        principalTable: "pog",
                        principalColumn: "pog_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pog_test",
                schema: "pfc",
                columns: table => new
                {
                    test_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pog_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tested_on = table.Column<DateOnly>(type: "date", nullable: false),
                    scenario = table.Column<string>(type: "text", nullable: false),
                    result = table.Column<string>(type: "text", nullable: false),
                    notes = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pog_test", x => x.test_id);
                    table.CheckConstraint("ck_pog_test_result", "result IN ('PASS', 'FAIL')");
                    table.ForeignKey(
                        name: "fk_pog_test_pog",
                        column: x => x.pog_id,
                        principalSchema: "pfc",
                        principalTable: "pog",
                        principalColumn: "pog_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_pog_product",
                schema: "pfc",
                table: "pog",
                column: "product_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pog_review_pog",
                schema: "pfc",
                table: "pog_review",
                columns: new[] { "pog_id", "reviewed_on" });

            migrationBuilder.CreateIndex(
                name: "ix_pog_test_pog",
                schema: "pfc",
                table: "pog_test",
                columns: new[] { "pog_id", "tested_on" });

            migrationBuilder.CreateIndex(
                name: "ux_regulatory_mapping_key",
                schema: "pfc",
                table: "regulatory_mapping",
                columns: new[] { "legal_entity_id", "product_code", "coverage_code", "regime", "code_list", "taxonomy_version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pog_review",
                schema: "pfc");

            migrationBuilder.DropTable(
                name: "pog_test",
                schema: "pfc");

            migrationBuilder.DropTable(
                name: "regulatory_mapping",
                schema: "pfc");

            migrationBuilder.DropTable(
                name: "pog",
                schema: "pfc");
        }
    }
}
