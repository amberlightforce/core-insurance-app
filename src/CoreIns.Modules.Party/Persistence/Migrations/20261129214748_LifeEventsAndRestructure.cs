using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Party.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LifeEventsAndRestructure : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "account_restructure",
                schema: "pty",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    source_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    moved_party_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    work_activity_ref = table.Column<string>(type: "text", nullable: true),
                    requested_on = table.Column<DateOnly>(type: "date", nullable: false),
                    requested_by = table.Column<string>(type: "text", nullable: false),
                    requested_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_account_restructure", x => x.request_id);
                    table.CheckConstraint("ck_account_restructure_kind", "kind IN ('MERGE','SPLIT','POLICY_MOVE')");
                    table.CheckConstraint("ck_account_restructure_status", "status IN ('REQUESTED','COMPLETED')");
                    table.ForeignKey(
                        name: "fk_account_restructure_source",
                        column: x => x.source_account_id,
                        principalSchema: "pty",
                        principalTable: "account",
                        principalColumn: "account_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_account_restructure_target",
                        column: x => x.target_account_id,
                        principalSchema: "pty",
                        principalTable: "account",
                        principalColumn: "account_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "life_event",
                schema: "pty",
                columns: table => new
                {
                    life_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    member_role = table.Column<string>(type: "text", nullable: true),
                    evidence_ref = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    reverse_reason = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_life_event", x => x.life_event_id);
                    table.CheckConstraint("ck_life_event_status", "status IN ('STARTED','COMPLETED','REVERSED')");
                    table.ForeignKey(
                        name: "fk_life_event_party",
                        column: x => x.party_id,
                        principalSchema: "pty",
                        principalTable: "party",
                        principalColumn: "party_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "life_event_effect",
                schema: "pty",
                columns: table => new
                {
                    effect_id = table.Column<Guid>(type: "uuid", nullable: false),
                    life_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_life_event_effect", x => x.effect_id);
                    table.CheckConstraint("ck_life_event_effect_kind", "kind IN ('MEMBER_ADDED','MEMBER_REMOVED')");
                    table.ForeignKey(
                        name: "fk_life_event_effect_event",
                        column: x => x.life_event_id,
                        principalSchema: "pty",
                        principalTable: "life_event",
                        principalColumn: "life_event_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_account_restructure_source",
                schema: "pty",
                table: "account_restructure",
                column: "source_account_id");

            migrationBuilder.CreateIndex(
                name: "IX_account_restructure_target_account_id",
                schema: "pty",
                table: "account_restructure",
                column: "target_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_life_event_party",
                schema: "pty",
                table: "life_event",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ix_life_event_effect_event",
                schema: "pty",
                table: "life_event_effect",
                column: "life_event_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "account_restructure",
                schema: "pty");

            migrationBuilder.DropTable(
                name: "life_event_effect",
                schema: "pty");

            migrationBuilder.DropTable(
                name: "life_event",
                schema: "pty");
        }
    }
}
