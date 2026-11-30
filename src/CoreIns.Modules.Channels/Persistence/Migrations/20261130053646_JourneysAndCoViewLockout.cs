using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Channels.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JourneysAndCoViewLockout : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "channel_session",
                schema: "chn",
                columns: table => new
                {
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: true),
                    anonymous = table.Column<bool>(type: "boolean", nullable: false),
                    channel = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    last_activity_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_session", x => x.session_id);
                    table.CheckConstraint("ck_channel_session_status", "status IN ('OPEN', 'EXPIRED')");
                });

            migrationBuilder.CreateTable(
                name: "co_view_attempt",
                schema: "chn",
                columns: table => new
                {
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor = table.Column<string>(type: "text", nullable: false),
                    attempted_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_co_view_attempt", x => x.attempt_id);
                });

            migrationBuilder.CreateTable(
                name: "journey_state",
                schema: "chn",
                columns: table => new
                {
                    journey_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journey_type = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    context = table.Column<string>(type: "jsonb", nullable: false),
                    product = table.Column<string>(type: "text", nullable: true),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    job_number = table.Column<string>(type: "text", nullable: true),
                    version_no = table.Column<int>(type: "integer", nullable: true),
                    quoted_premium = table.Column<decimal>(type: "numeric(19,4)", nullable: true),
                    quoted_taxes = table.Column<decimal>(type: "numeric(19,4)", nullable: true),
                    quoted_total = table.Column<decimal>(type: "numeric(19,4)", nullable: true),
                    currency = table.Column<string>(type: "char(3)", nullable: true),
                    quote_valid_until = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    bindable = table.Column<bool>(type: "boolean", nullable: false),
                    uw_referred = table.Column<bool>(type: "boolean", nullable: false),
                    payment_plan_option = table.Column<string>(type: "text", nullable: true),
                    payment_method = table.Column<string>(type: "text", nullable: true),
                    payment_link = table.Column<string>(type: "text", nullable: true),
                    payment_reference = table.Column<string>(type: "text", nullable: true),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_number = table.Column<string>(type: "text", nullable: true),
                    cover_note_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    resume_until = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_journey_state", x => x.journey_id);
                    table.CheckConstraint("ck_journey_state_purchased", "status <> 'PURCHASED' OR (policy_id IS NOT NULL AND policy_number IS NOT NULL)");
                    table.CheckConstraint("ck_journey_state_status", "status IN ('DRAFT', 'QUOTED', 'PAYMENT_PENDING', 'REFERRED', 'PURCHASED', 'ABANDONED', 'EXPIRED')");
                    table.CheckConstraint("ck_journey_state_total", "quoted_total IS NULL OR quoted_total >= 0");
                    table.CheckConstraint("ck_journey_state_type", "journey_type IN ('MOTOR', 'HOME')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_session_subject",
                schema: "chn",
                table: "channel_session",
                columns: new[] { "legal_entity_id", "subject", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_co_view_attempt_actor",
                schema: "chn",
                table: "co_view_attempt",
                columns: new[] { "legal_entity_id", "actor", "attempted_at" });

            migrationBuilder.CreateIndex(
                name: "ix_co_view_attempt_entity",
                schema: "chn",
                table: "co_view_attempt",
                columns: new[] { "legal_entity_id", "attempted_at" });

            migrationBuilder.CreateIndex(
                name: "ix_journey_state_job",
                schema: "chn",
                table: "journey_state",
                columns: new[] { "legal_entity_id", "job_id" });

            migrationBuilder.CreateIndex(
                name: "ix_journey_state_subject",
                schema: "chn",
                table: "journey_state",
                columns: new[] { "legal_entity_id", "subject", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_session",
                schema: "chn");

            migrationBuilder.DropTable(
                name: "co_view_attempt",
                schema: "chn");

            migrationBuilder.DropTable(
                name: "journey_state",
                schema: "chn");
        }
    }
}
