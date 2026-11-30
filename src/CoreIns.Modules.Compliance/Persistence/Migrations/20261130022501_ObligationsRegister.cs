using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Compliance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ObligationsRegister : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "control",
                schema: "cmp",
                columns: table => new
                {
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    control_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    owner_role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    frequency = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requirement_ids = table.Column<string[]>(type: "text[]", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_control", x => new { x.legal_entity_id, x.control_id });
                    table.CheckConstraint("ck_control_frequency", "frequency IN ('CONTINUOUS','MONTHLY','QUARTERLY','ANNUAL','ON_EVENT')");
                });

            migrationBuilder.CreateTable(
                name: "obligation",
                schema: "cmp",
                columns: table => new
                {
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    source = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    owner_role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    jurisdiction = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_obligation", x => new { x.legal_entity_id, x.code });
                    table.CheckConstraint("ck_obligation_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_obligation_status", "status IN ('DRAFT','ACTIVE','RETIRED')");
                });

            migrationBuilder.CreateTable(
                name: "obligation_link",
                schema: "cmp",
                columns: table => new
                {
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    obligation_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    target_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_moscow = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    target_phase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_obligation_link", x => new { x.legal_entity_id, x.obligation_code, x.target_type, x.target_id });
                    table.CheckConstraint("ck_obligation_link_type", "target_type IN ('REQ','BR','NFR','CLOCK','PACK_RULE','CONTROL')");
                });

            migrationBuilder.CreateTable(
                name: "regulatory_change",
                schema: "cmp",
                columns: table => new
                {
                    change_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    source = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    summary = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    effective_date = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    jurisdiction = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    impact_level = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    assessment = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    obligation_codes = table.Column<string[]>(type: "text[]", nullable: false),
                    raised_by = table.Column<string>(type: "text", nullable: false),
                    raised_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    assessed_by = table.Column<string>(type: "text", nullable: true),
                    assessed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_regulatory_change", x => x.change_id);
                    table.CheckConstraint("ck_regulatory_change_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_regulatory_change_status", "status IN ('NEW','IN_ASSESSMENT','ASSESSED','NOT_APPLICABLE')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_obligation_link_target",
                schema: "cmp",
                table: "obligation_link",
                columns: new[] { "legal_entity_id", "target_type", "target_id" });

            migrationBuilder.CreateIndex(
                name: "ix_regulatory_change_status",
                schema: "cmp",
                table: "regulatory_change",
                columns: new[] { "legal_entity_id", "status", "raised_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "control",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "obligation",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "obligation_link",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "regulatory_change",
                schema: "cmp");
        }
    }
}
