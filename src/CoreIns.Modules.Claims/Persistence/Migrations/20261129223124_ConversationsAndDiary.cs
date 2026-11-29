using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Claims.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConversationsAndDiary : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "conversation",
                schema: "clm",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "text", nullable: false),
                    template_code = table.Column<string>(type: "text", nullable: false),
                    language = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    text_encrypted = table.Column<byte[]>(type: "bytea", nullable: false),
                    scheduled_for = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    sent_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    failure_reason = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_conversation", x => x.message_id);
                    table.CheckConstraint("ck_conversation_channel", "channel IN ('EMAIL', 'SMS', 'LETTER')");
                    table.CheckConstraint("ck_conversation_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_conversation_language", "language IN ('el', 'en')");
                    table.CheckConstraint("ck_conversation_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_conversation_scheduled", "status <> 'SCHEDULED' OR scheduled_for IS NOT NULL");
                    table.CheckConstraint("ck_conversation_sent", "status <> 'SENT' OR sent_at IS NOT NULL");
                    table.CheckConstraint("ck_conversation_status", "status IN ('SCHEDULED', 'SENT', 'FAILED', 'CANCELLED')");
                });

            migrationBuilder.CreateTable(
                name: "diary_entry",
                schema: "clm",
                columns: table => new
                {
                    diary_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    assignee = table.Column<string>(type: "text", nullable: true),
                    title = table.Column<string>(type: "text", nullable: false),
                    note_encrypted = table.Column<byte[]>(type: "bytea", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    activity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction = table.Column<string>(type: "char(2)", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_diary_entry", x => x.diary_id);
                    table.CheckConstraint("ck_diary_entry_done", "(status = 'DONE') = (completed_at IS NOT NULL)");
                    table.CheckConstraint("ck_diary_entry_jurisdiction", "jurisdiction ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_diary_entry_record_version", "record_version >= 1");
                    table.CheckConstraint("ck_diary_entry_status", "status IN ('OPEN', 'DONE')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_conversation_claim",
                schema: "clm",
                table: "conversation",
                columns: new[] { "legal_entity_id", "claim_id", "created_at", "message_id" });

            migrationBuilder.CreateIndex(
                name: "ix_conversation_due",
                schema: "clm",
                table: "conversation",
                columns: new[] { "legal_entity_id", "scheduled_for" },
                filter: "status = 'SCHEDULED'");

            migrationBuilder.CreateIndex(
                name: "ix_diary_entry_claim",
                schema: "clm",
                table: "diary_entry",
                columns: new[] { "legal_entity_id", "claim_id", "due_date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "conversation",
                schema: "clm");

            migrationBuilder.DropTable(
                name: "diary_entry",
                schema: "clm");
        }
    }
}
