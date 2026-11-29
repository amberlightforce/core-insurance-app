using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Product.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReferenceTables : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "legacy_xref",
                schema: "pfc",
                columns: table => new
                {
                    xref_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    legacy_scheme = table.Column<string>(type: "text", nullable: false),
                    legacy_code = table.Column<string>(type: "text", nullable: false),
                    product_code = table.Column<string>(type: "text", nullable: false),
                    coverage_code = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_xref", x => x.xref_id);
                    table.CheckConstraint("ck_legacy_xref_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                });

            migrationBuilder.CreateTable(
                name: "reference_table",
                schema: "pfc",
                columns: table => new
                {
                    reference_table_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    table_code = table.Column<string>(type: "text", nullable: false),
                    version_label = table.Column<string>(type: "text", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    content_hash = table.Column<string>(type: "char(64)", nullable: false),
                    rows_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reference_table", x => x.reference_table_id);
                    table.CheckConstraint("ck_reference_table_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_reference_table_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_reference_table_window", "effective_to IS NULL OR effective_to > effective_from");
                });

            migrationBuilder.CreateIndex(
                name: "ux_legacy_xref_code",
                schema: "pfc",
                table: "legacy_xref",
                columns: new[] { "legal_entity_id", "legacy_scheme", "legacy_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reference_table_effective",
                schema: "pfc",
                table: "reference_table",
                columns: new[] { "legal_entity_id", "table_code", "effective_from" });

            migrationBuilder.CreateIndex(
                name: "ux_reference_table_version",
                schema: "pfc",
                table: "reference_table",
                columns: new[] { "legal_entity_id", "table_code", "version_label" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "legacy_xref",
                schema: "pfc");

            migrationBuilder.DropTable(
                name: "reference_table",
                schema: "pfc");
        }
    }
}
