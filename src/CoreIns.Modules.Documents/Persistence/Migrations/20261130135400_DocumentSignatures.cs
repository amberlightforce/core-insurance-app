using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Documents.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentSignatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "signature_envelope",
                schema: "doc",
                columns: table => new
                {
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_module = table.Column<string>(type: "text", nullable: false),
                    subject_type = table.Column<string>(type: "text", nullable: false),
                    subject_id = table.Column<string>(type: "text", nullable: false),
                    level = table.Column<string>(type: "text", nullable: false),
                    provider = table.Column<string>(type: "text", nullable: false),
                    provider_ref = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    deadline = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    documents = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    sent_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    voided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    void_reason = table.Column<string>(type: "text", nullable: true),
                    row_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_signature_envelope", x => x.envelope_id);
                    table.CheckConstraint("ck_signature_envelope_status", "status IN ('Draft','Sent','Completed','Declined','Expired','Voided')");
                });

            migrationBuilder.CreateTable(
                name: "signature_event",
                schema: "doc",
                columns: table => new
                {
                    signature_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    signer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    provider = table.Column<string>(type: "text", nullable: false),
                    provider_event_id = table.Column<string>(type: "text", nullable: false),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    received_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_signature_event", x => x.signature_event_id);
                    table.ForeignKey(
                        name: "fk_signature_event_envelope",
                        column: x => x.envelope_id,
                        principalSchema: "doc",
                        principalTable: "signature_envelope",
                        principalColumn: "envelope_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "signer",
                schema: "doc",
                columns: table => new
                {
                    signer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    masked_identifier = table.Column<string>(type: "text", nullable: false),
                    identifier_hash = table.Column<string>(type: "char(64)", nullable: false),
                    sign_order = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    reminder_count = table.Column<int>(type: "integer", nullable: false),
                    last_reminded_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    signed_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_signer", x => x.signer_id);
                    table.CheckConstraint("ck_signer_status", "status IN ('Pending','Notified','Viewed','Signed','Declined')");
                    table.ForeignKey(
                        name: "fk_signer_envelope",
                        column: x => x.envelope_id,
                        principalSchema: "doc",
                        principalTable: "signature_envelope",
                        principalColumn: "envelope_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_signature_envelope_created",
                schema: "doc",
                table: "signature_envelope",
                columns: new[] { "legal_entity_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_signature_envelope_subject",
                schema: "doc",
                table: "signature_envelope",
                columns: new[] { "subject_module", "subject_type", "subject_id" });

            migrationBuilder.CreateIndex(
                name: "ix_signature_event_envelope",
                schema: "doc",
                table: "signature_event",
                column: "envelope_id");

            migrationBuilder.CreateIndex(
                name: "ux_signature_event_provider",
                schema: "doc",
                table: "signature_event",
                columns: new[] { "provider", "provider_event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_signer_envelope",
                schema: "doc",
                table: "signer",
                column: "envelope_id");

            migrationBuilder.CreateIndex(
                name: "ix_signer_party",
                schema: "doc",
                table: "signer",
                column: "party_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "signature_event",
                schema: "doc");

            migrationBuilder.DropTable(
                name: "signer",
                schema: "doc");

            migrationBuilder.DropTable(
                name: "signature_envelope",
                schema: "doc");
        }
    }
}
