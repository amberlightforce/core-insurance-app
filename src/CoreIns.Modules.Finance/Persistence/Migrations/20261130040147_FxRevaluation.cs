using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Finance.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FxRevaluation : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "fx_rate",
                schema: "fin",
                columns: table => new
                {
                    rate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_currency = table.Column<string>(type: "char(3)", nullable: false),
                    quote_currency = table.Column<string>(type: "char(3)", nullable: false),
                    rate_date = table.Column<DateOnly>(type: "date", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(19,8)", nullable: false),
                    rate_type = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    recorded_by = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fx_rate", x => x.rate_id);
                    table.CheckConstraint("ck_fx_rate_pair", "base_currency <> quote_currency");
                    table.CheckConstraint("ck_fx_rate_positive", "rate > 0");
                    table.CheckConstraint("ck_fx_rate_status", "legal_status IN ('Settled','Unverified')");
                    table.CheckConstraint("ck_fx_rate_type", "rate_type IN ('SPOT','GROUP_MONTH_END','REFERENCE')");
                });

            migrationBuilder.CreateTable(
                name: "fx_run",
                schema: "fin",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    period_code = table.Column<string>(type: "text", nullable: false),
                    books_key = table.Column<string>(type: "text", nullable: false),
                    functional_currency = table.Column<string>(type: "char(3)", nullable: false),
                    presentation_currency = table.Column<string>(type: "char(3)", nullable: true),
                    sequence_no = table.Column<int>(type: "integer", nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    rate_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    journal_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "char(64)", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fx_run", x => x.run_id);
                    table.CheckConstraint("ck_fx_run_kind", "kind IN ('REVALUATION','TRANSLATION')");
                    table.CheckConstraint("ck_fx_run_period", "period_code ~ '^[0-9]{4}-(0[1-9]|1[0-2])$'");
                    table.CheckConstraint("ck_fx_run_status", "legal_status IN ('Settled','Unverified')");
                });

            migrationBuilder.CreateTable(
                name: "fx_run_line",
                schema: "fin",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    book = table.Column<string>(type: "text", nullable: false),
                    account_code = table.Column<string>(type: "text", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    original = table.Column<decimal>(type: "numeric(19,2)", nullable: true),
                    rate = table.Column<decimal>(type: "numeric(19,8)", nullable: true),
                    before_amount = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    after_amount = table.Column<decimal>(type: "numeric(19,2)", nullable: false),
                    difference = table.Column<decimal>(type: "numeric(19,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fx_run_line", x => new { x.run_id, x.line_no });
                    table.ForeignKey(
                        name: "fk_fx_run_line_run",
                        column: x => x.run_id,
                        principalSchema: "fin",
                        principalTable: "fx_run",
                        principalColumn: "run_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_fx_rate_day",
                schema: "fin",
                table: "fx_rate",
                columns: new[] { "legal_entity_id", "base_currency", "quote_currency", "rate_type", "rate_date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_fx_run_sequence",
                schema: "fin",
                table: "fx_run",
                columns: new[] { "legal_entity_id", "kind", "period_code", "books_key", "presentation_currency", "sequence_no" },
                unique: true);

            migrationBuilder.Sql(FxAccounts.AddAccount);
            migrationBuilder.Sql(FxAccounts.Triggers);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(FxAccounts.DropTriggers);

            migrationBuilder.DropTable(
                name: "fx_rate",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "fx_run_line",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "fx_run",
                schema: "fin");

            migrationBuilder.Sql(FxAccounts.RemoveAccount);
        }
    }
}
