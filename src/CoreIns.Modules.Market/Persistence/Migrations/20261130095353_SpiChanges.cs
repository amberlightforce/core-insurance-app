using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Market.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SpiChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "spi_change",
                schema: "mkt",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    spi = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    implementation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reason = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    expiry = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    requested_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    requested_principal = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    requested_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    decided_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_principal = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_spi_change", x => x.id);
                    table.CheckConstraint("ck_spi_change_kind", "kind IN ('BIND', 'SUSPEND')");
                    table.CheckConstraint("ck_spi_change_shape", "(kind = 'BIND' AND implementation IS NOT NULL) OR (kind = 'SUSPEND' AND expiry IS NOT NULL)");
                    table.CheckConstraint("ck_spi_change_status", "status IN ('PENDING_APPROVAL', 'APPLIED')");
                    table.ForeignKey(
                        name: "fk_spi_change_legal_entity",
                        column: x => x.legal_entity_id,
                        principalSchema: "mkt",
                        principalTable: "legal_entity",
                        principalColumn: "legal_entity_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_spi_change_entity_spi",
                schema: "mkt",
                table: "spi_change",
                columns: new[] { "legal_entity_id", "spi", "kind", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_spi_change_pending",
                schema: "mkt",
                table: "spi_change",
                columns: new[] { "legal_entity_id", "spi", "kind" },
                unique: true,
                filter: "status = 'PENDING_APPROVAL'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "spi_change",
                schema: "mkt");
        }
    }
}
