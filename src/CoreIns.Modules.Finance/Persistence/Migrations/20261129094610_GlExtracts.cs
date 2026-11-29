using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Finance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GlExtracts : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "gl_extract",
                schema: "fin",
                columns: table => new
                {
                    extract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_code = table.Column<string>(type: "text", nullable: false),
                    target = table.Column<string>(type: "text", nullable: false),
                    book = table.Column<string>(type: "text", nullable: false),
                    sequence_no = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    total_debit = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    total_credit = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    file_name = table.Column<string>(type: "text", nullable: false),
                    content_type = table.Column<string>(type: "text", nullable: false),
                    sha256 = table.Column<string>(type: "text", nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    lock_count = table.Column<int>(type: "integer", nullable: false),
                    generated_by = table.Column<string>(type: "text", nullable: false),
                    generated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    ack_reference = table.Column<string>(type: "text", nullable: true),
                    ack_message = table.Column<string>(type: "text", nullable: true),
                    acked_by = table.Column<string>(type: "text", nullable: true),
                    acked_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gl_extract", x => x.extract_id);
                    table.CheckConstraint("ck_gl_extract_hash", "sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_gl_extract_kind", "kind IN ('INITIAL','CORRECTIVE')");
                    table.CheckConstraint("ck_gl_extract_period", "period_code ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                    table.CheckConstraint("ck_gl_extract_status", "status IN ('GENERATED','ACKNOWLEDGED','REJECTED')");
                });

            migrationBuilder.CreateTable(
                name: "gl_extract_line",
                schema: "fin",
                columns: table => new
                {
                    extract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    book = table.Column<string>(type: "text", nullable: false),
                    account_code = table.Column<string>(type: "text", nullable: false),
                    debit = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    credit = table.Column<decimal>(type: "numeric(19,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gl_extract_line", x => new { x.extract_id, x.line_no });
                    table.ForeignKey(
                        name: "fk_gl_extract_line_extract",
                        column: x => x.extract_id,
                        principalSchema: "fin",
                        principalTable: "gl_extract",
                        principalColumn: "extract_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_gl_extract_sequence",
                schema: "fin",
                table: "gl_extract",
                columns: new[] { "legal_entity_id", "period_code", "target", "book", "sequence_no" },
                unique: true);

            migrationBuilder.Sql(GlExtractSql.Triggers);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(GlExtractSql.DropTriggers);
            migrationBuilder.DropTable(
                name: "gl_extract_line",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "gl_extract",
                schema: "fin");
        }
    }
}
