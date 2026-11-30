using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Compliance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EvidenceAndImportLedger : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "evidence",
                schema: "cmp",
                columns: table => new
                {
                    evidence_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requirement_id = table.Column<string>(type: "text", nullable: false),
                    control_id = table.Column<string>(type: "text", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    evidence_type = table.Column<string>(type: "text", nullable: false),
                    content_ref = table.Column<string>(type: "text", nullable: true),
                    content_hash = table.Column<string>(type: "text", nullable: true),
                    collected_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    dedupe_key = table.Column<string>(type: "text", nullable: false),
                    submitted_by = table.Column<string>(type: "text", nullable: false),
                    submitted_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evidence", x => x.evidence_id);
                });

            migrationBuilder.CreateTable(
                name: "import_ledger",
                schema: "cmp",
                columns: table => new
                {
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_type = table.Column<string>(type: "text", nullable: false),
                    legacy_id = table.Column<string>(type: "text", nullable: false),
                    core_id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    imported_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_import_ledger", x => new { x.legal_entity_id, x.object_type, x.legacy_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_evidence_requirement_control",
                schema: "cmp",
                table: "evidence",
                columns: new[] { "legal_entity_id", "requirement_id", "control_id" });

            migrationBuilder.CreateIndex(
                name: "ux_evidence_dedupe",
                schema: "cmp",
                table: "evidence",
                columns: new[] { "legal_entity_id", "dedupe_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "evidence",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "import_ledger",
                schema: "cmp");
        }
    }
}
