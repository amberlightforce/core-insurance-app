using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Migration.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HandoverUnits : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "handover_unit",
                schema: "mig",
                columns: table => new
                {
                    unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    wave_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    unit_key = table.Column<string>(type: "text", nullable: false),
                    policy_key = table.Column<string>(type: "text", nullable: false),
                    cut_date = table.Column<DateOnly>(type: "date", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    legal_status = table.Column<string>(type: "text", nullable: false),
                    handover_id = table.Column<string>(type: "text", nullable: true),
                    handover_note = table.Column<string>(type: "text", nullable: true),
                    evidence_ref = table.Column<string>(type: "text", nullable: true),
                    registered_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    registered_by = table.Column<string>(type: "text", nullable: false),
                    handed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    confirmed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    confirmed_by = table.Column<string>(type: "text", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_handover_unit", x => x.unit_id);
                    table.CheckConstraint("ck_handover_unit_kind", "kind IN ('BUREAU_VEHICLE','FISCAL_DOCUMENT')");
                    table.CheckConstraint("ck_handover_unit_legal", "legal_status IN ('UNVERIFIED','PENDING_OPINION','SETTLED')");
                    table.CheckConstraint("ck_handover_unit_state", "state IN ('PENDING','HANDED','CONFIRMED')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_handover_unit_wave_state",
                schema: "mig",
                table: "handover_unit",
                columns: new[] { "legal_entity_id", "wave_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ux_handover_unit_key",
                schema: "mig",
                table: "handover_unit",
                columns: new[] { "legal_entity_id", "wave_id", "kind", "unit_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "handover_unit",
                schema: "mig");
        }
    }
}
