using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Market.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TerminologyBase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "terminology_entry",
                schema: "mkt",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    term = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    renderings = table.Column<string>(type: "jsonb", nullable: false),
                    proposed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    proposed_principal = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    proposed_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    decided_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_principal = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terminology_entry", x => x.id);
                    table.CheckConstraint("ck_terminology_entry_status", "status IN ('PENDING_APPROVAL', 'APPROVED', 'REJECTED', 'SUPERSEDED')");
                });

            migrationBuilder.CreateIndex(
                name: "ux_terminology_entry_pending",
                schema: "mkt",
                table: "terminology_entry",
                column: "term_key",
                unique: true,
                filter: "status = 'PENDING_APPROVAL'");

            migrationBuilder.CreateIndex(
                name: "ux_terminology_entry_version",
                schema: "mkt",
                table: "terminology_entry",
                columns: new[] { "term_key", "version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "terminology_entry",
                schema: "mkt");
        }
    }
}
