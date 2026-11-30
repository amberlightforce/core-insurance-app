using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Compliance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TaxonomyAndXbrl : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "taxonomy_package",
                schema: "cmp",
                columns: table => new
                {
                    taxonomy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    @namespace = table.Column<string>(name: "namespace", type: "character varying(300)", maxLength: 300, nullable: false),
                    prefix = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    legal_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reference_periods = table.Column<string[]>(type: "text[]", nullable: false),
                    data_points = table.Column<string>(type: "jsonb", nullable: false),
                    data_point_count = table.Column<int>(type: "integer", nullable: false),
                    archive_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    imported_by = table.Column<string>(type: "text", nullable: false),
                    imported_by_keys = table.Column<string[]>(type: "text[]", nullable: false),
                    imported_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    activated_by = table.Column<string>(type: "text", nullable: true),
                    activated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_taxonomy_package", x => x.taxonomy_id);
                    table.CheckConstraint("ck_taxonomy_package_legal_status", "legal_status IN ('Unverified','PendingOpinion','Settled')");
                    table.CheckConstraint("ck_taxonomy_package_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_taxonomy_package_status", "status IN ('IMPORTED','ACTIVE','RETIRED')");
                });

            migrationBuilder.CreateTable(
                name: "xbrl_instance",
                schema: "cmp",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    submission_id = table.Column<Guid>(type: "uuid", nullable: false),
                    taxonomy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    archive_id = table.Column<Guid>(type: "uuid", nullable: false),
                    instance_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    fact_count = table.Column<int>(type: "integer", nullable: false),
                    rendered_by = table.Column<string>(type: "text", nullable: false),
                    rendered_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_xbrl_instance", x => x.instance_id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_taxonomy_package_version",
                schema: "cmp",
                table: "taxonomy_package",
                columns: new[] { "legal_entity_id", "package_code", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_xbrl_instance_submission",
                schema: "cmp",
                table: "xbrl_instance",
                columns: new[] { "legal_entity_id", "submission_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "taxonomy_package",
                schema: "cmp");

            migrationBuilder.DropTable(
                name: "xbrl_instance",
                schema: "cmp");
        }
    }
}
