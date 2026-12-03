using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Data.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DataPurposeGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "purpose_grant",
                schema: "dat",
                columns: table => new
                {
                    grant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity = table.Column<string>(type: "text", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    data_set = table.Column<string>(type: "text", nullable: false),
                    columns = table.Column<string>(type: "text", nullable: false),
                    grantee = table.Column<string>(type: "text", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    requested_by = table.Column<string>(type: "text", nullable: false),
                    requested_on_behalf_of = table.Column<string>(type: "text", nullable: true),
                    requested_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    decision_note = table.Column<string>(type: "text", nullable: true),
                    revoked_by = table.Column<string>(type: "text", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    revoke_reason = table.Column<string>(type: "text", nullable: true),
                    record_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purpose_grant", x => x.grant_id);
                    table.CheckConstraint("ck_purpose_grant_second_person", "decided_by IS NULL OR (decided_by <> requested_by AND decided_by <> grantee)");
                    table.CheckConstraint("ck_purpose_grant_status", "status IN ('REQUESTED','ACTIVE','REJECTED','REVOKED')");
                });

            migrationBuilder.CreateTable(
                name: "subject_link",
                schema: "dat",
                columns: table => new
                {
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_token = table.Column<string>(type: "text", nullable: false),
                    legal_entity = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    business_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    restricted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    anonymised_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subject_link", x => x.link_id);
                    table.CheckConstraint("ck_subject_link_kind", "kind IN ('POLICY','INVOICE','CLAIM')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_purpose_grant_grantee",
                schema: "dat",
                table: "purpose_grant",
                columns: new[] { "legal_entity", "grantee", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_subject_link_business",
                schema: "dat",
                table: "subject_link",
                columns: new[] { "kind", "business_id" });

            migrationBuilder.CreateIndex(
                name: "ux_subject_link",
                schema: "dat",
                table: "subject_link",
                columns: new[] { "subject_token", "legal_entity", "kind", "business_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "purpose_grant",
                schema: "dat");

            migrationBuilder.DropTable(
                name: "subject_link",
                schema: "dat");
        }
    }
}
