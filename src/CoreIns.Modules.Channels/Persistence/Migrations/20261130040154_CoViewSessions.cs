using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Channels.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CoViewSessions : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "co_view_session",
                schema: "chn",
                columns: table => new
                {
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code_hash = table.Column<string>(type: "text", nullable: false),
                    consent_method = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    offered_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    offer_expires_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    staff_actor = table.Column<string>(type: "text", nullable: true),
                    started_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    expires_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    ended_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    ended_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_co_view_session", x => x.session_id);
                    table.CheckConstraint("ck_co_view_session_started", "state IN ('OFFERED', 'WITHDRAWN') OR (staff_actor IS NOT NULL AND started_at IS NOT NULL AND expires_at IS NOT NULL)");
                    table.CheckConstraint("ck_co_view_session_state", "state IN ('OFFERED', 'ACTIVE', 'ENDED', 'WITHDRAWN')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_co_view_session_code",
                schema: "chn",
                table: "co_view_session",
                columns: new[] { "legal_entity_id", "code_hash", "state" });

            migrationBuilder.CreateIndex(
                name: "ix_co_view_session_party",
                schema: "chn",
                table: "co_view_session",
                columns: new[] { "legal_entity_id", "party_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ux_co_view_session_offer",
                schema: "chn",
                table: "co_view_session",
                columns: new[] { "legal_entity_id", "code_hash" },
                unique: true,
                filter: "state = 'OFFERED'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "co_view_session",
                schema: "chn");
        }
    }
}
