using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Migration.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LegacyArchive : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "archive_document",
                schema: "mig",
                columns: table => new
                {
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "text", nullable: false),
                    object_type = table.Column<string>(type: "text", nullable: false),
                    legacy_key = table.Column<string>(type: "text", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: true),
                    retention_class = table.Column<string>(type: "text", nullable: false),
                    closed_on = table.Column<DateOnly>(type: "date", nullable: false),
                    retention_end = table.Column<DateOnly>(type: "date", nullable: false),
                    retention_legal_status = table.Column<string>(type: "text", nullable: false),
                    archive_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_hash = table.Column<string>(type: "text", nullable: false),
                    field_names = table.Column<string>(type: "jsonb", nullable: false),
                    loaded_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    loaded_by = table.Column<string>(type: "text", nullable: false),
                    verified_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    verified_ok = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_archive_document", x => x.document_id);
                    table.CheckConstraint("ck_archive_document_class", "retention_class IN ('CLAIM_CLOSED','POLICY_EXPIRED','QUOTE_LAPSED')");
                    table.CheckConstraint("ck_archive_document_legal", "retention_legal_status IN ('UNVERIFIED','PENDING_OPINION','SETTLED')");
                });

            migrationBuilder.CreateTable(
                name: "archive_note",
                schema: "mig",
                columns: table => new
                {
                    note_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dsar_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    note = table.Column<string>(type: "text", nullable: false),
                    record_count = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_archive_note", x => x.note_id);
                });

            migrationBuilder.CreateTable(
                name: "decommission_task",
                schema: "mig",
                columns: table => new
                {
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    evidence_ref = table.Column<string>(type: "text", nullable: true),
                    attested_by = table.Column<string>(type: "text", nullable: false),
                    attested_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_decommission_task", x => x.task_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_archive_document_party",
                schema: "mig",
                table: "archive_document",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ux_archive_document_key",
                schema: "mig",
                table: "archive_document",
                columns: new[] { "legal_entity_id", "module", "object_type", "legacy_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_archive_note_party",
                schema: "mig",
                table: "archive_note",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ux_archive_note_task",
                schema: "mig",
                table: "archive_note",
                columns: new[] { "legal_entity_id", "dsar_id", "task_id", "party_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_decommission_task_code",
                schema: "mig",
                table: "decommission_task",
                columns: new[] { "legal_entity_id", "code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "archive_document",
                schema: "mig");

            migrationBuilder.DropTable(
                name: "archive_note",
                schema: "mig");

            migrationBuilder.DropTable(
                name: "decommission_task",
                schema: "mig");
        }
    }
}
