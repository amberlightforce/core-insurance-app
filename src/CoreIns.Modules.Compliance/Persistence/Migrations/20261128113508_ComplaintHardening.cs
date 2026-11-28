using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Compliance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ComplaintHardening : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "redress_payment_ref",
                schema: "cmp",
                table: "complaint",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "redress_reason",
                schema: "cmp",
                table: "complaint",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "complaint_procedure",
                schema: "cmp",
                columns: table => new
                {
                    procedure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    language = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<string>(type: "text", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    published_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    published = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_complaint_procedure", x => x.procedure_id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_complaint_procedure_published",
                schema: "cmp",
                table: "complaint_procedure",
                columns: new[] { "legal_entity_id", "language" },
                unique: true,
                filter: "published");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "complaint_procedure",
                schema: "cmp");

            migrationBuilder.DropColumn(
                name: "redress_payment_ref",
                schema: "cmp",
                table: "complaint");

            migrationBuilder.DropColumn(
                name: "redress_reason",
                schema: "cmp",
                table: "complaint");
        }
    }
}
