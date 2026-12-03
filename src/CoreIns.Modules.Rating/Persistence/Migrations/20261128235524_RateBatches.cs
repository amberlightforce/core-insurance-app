using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Rating.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RateBatches : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rate_batch",
                schema: "rat",
                columns: table => new
                {
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    priority_class = table.Column<string>(type: "text", nullable: false),
                    origin = table.Column<string>(type: "text", nullable: false),
                    item_count = table.Column<int>(type: "integer", nullable: false),
                    lease_until = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    finished_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rate_batch", x => x.batch_id);
                    table.CheckConstraint("ck_rate_batch_origin", "origin IN ('LIVE', 'MIGRATION')");
                    table.CheckConstraint("ck_rate_batch_priority", "priority_class IN ('HIGH', 'NORMAL', 'LOW')");
                    table.CheckConstraint("ck_rate_batch_status", "status IN ('QUEUED', 'RUNNING', 'COMPLETED', 'COMPLETED_WITH_ERRORS', 'CANCELLED')");
                });

            migrationBuilder.CreateTable(
                name: "rate_batch_item",
                schema: "rat",
                columns: table => new
                {
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<int>(type: "integer", nullable: false),
                    item_key = table.Column<string>(type: "text", nullable: false),
                    request = table.Column<string>(type: "jsonb", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    worksheet_id = table.Column<string>(type: "char(64)", nullable: true),
                    coverage_premium_total = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    tax_total = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    gross_total = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    currency = table.Column<string>(type: "char(3)", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    rated_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rate_batch_item", x => new { x.batch_id, x.seq });
                    table.CheckConstraint("ck_rate_batch_item_outcome", "outcome IN ('PENDING', 'RATED', 'FAILED', 'CANCELLED')");
                    table.ForeignKey(
                        name: "fk_rate_batch_item_batch",
                        column: x => x.batch_id,
                        principalSchema: "rat",
                        principalTable: "rate_batch",
                        principalColumn: "batch_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_rate_batch_entity_status",
                schema: "rat",
                table: "rate_batch",
                columns: new[] { "legal_entity_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_rate_batch_item_outcome",
                schema: "rat",
                table: "rate_batch_item",
                columns: new[] { "batch_id", "outcome" });

            migrationBuilder.CreateIndex(
                name: "ux_rate_batch_item_key",
                schema: "rat",
                table: "rate_batch_item",
                columns: new[] { "batch_id", "item_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rate_batch_item",
                schema: "rat");

            migrationBuilder.DropTable(
                name: "rate_batch",
                schema: "rat");
        }
    }
}
