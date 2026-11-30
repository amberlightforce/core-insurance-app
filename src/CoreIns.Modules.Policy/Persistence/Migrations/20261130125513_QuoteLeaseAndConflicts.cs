using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Policy.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuoteLeaseAndConflicts : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "base_risk_tree",
                schema: "pol",
                table: "job",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "job_conflict",
                schema: "pol",
                columns: table => new
                {
                    conflict_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_no = table.Column<int>(type: "integer", nullable: false),
                    base_transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    element_key = table.Column<string>(type: "text", nullable: false),
                    field = table.Column<string>(type: "text", nullable: true),
                    kind = table.Column<string>(type: "text", nullable: false),
                    original = table.Column<string>(type: "text", nullable: true),
                    yours = table.Column<string>(type: "text", nullable: true),
                    theirs = table.Column<string>(type: "text", nullable: true),
                    rule = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_conflict", x => x.conflict_id);
                    table.CheckConstraint("ck_job_conflict_kind", "kind IN ('FIELD_CHANGED', 'ELEMENT_REMOVED_BY_OTHER', 'ELEMENT_REMOVED_BY_YOU')");
                    table.CheckConstraint("ck_job_conflict_section", "section IN ('vehicles', 'drivers', 'coverages', 'questionSets')");
                    table.CheckConstraint("ck_job_conflict_state", "state IN ('OPEN', 'ACCEPT_YOURS', 'DISCARD_YOURS', 'SUPERSEDED')");
                });

            migrationBuilder.CreateTable(
                name: "job_lease",
                schema: "pol",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    holder = table.Column<string>(type: "text", nullable: false),
                    acquired_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    released_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_lease", x => x.job_id);
                    table.CheckConstraint("ck_job_lease_period", "expires_at > acquired_at");
                });

            migrationBuilder.CreateIndex(
                name: "ix_job_conflict_job_state",
                schema: "pol",
                table: "job_conflict",
                columns: new[] { "job_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ux_job_conflict_path",
                schema: "pol",
                table: "job_conflict",
                columns: new[] { "job_id", "version_no", "base_transaction_id", "section", "element_key", "field" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "job_conflict",
                schema: "pol");

            migrationBuilder.DropTable(
                name: "job_lease",
                schema: "pol");

            migrationBuilder.DropColumn(
                name: "base_risk_tree",
                schema: "pol",
                table: "job");
        }
    }
}
