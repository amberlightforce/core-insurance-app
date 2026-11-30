using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Channels.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerFoundation : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "api_product",
                schema: "chn",
                columns: table => new
                {
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<string>(type: "text", nullable: false),
                    scopes = table.Column<string[]>(type: "text[]", nullable: false),
                    rate_limit_per_minute = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_api_product", x => x.product_id);
                    table.CheckConstraint("ck_api_product_rate", "rate_limit_per_minute >= 1");
                    table.CheckConstraint("ck_api_product_state", "state IN ('DRAFT', 'PUBLISHED', 'DEPRECATED', 'RETIRED')");
                });

            migrationBuilder.CreateTable(
                name: "client",
                schema: "chn",
                columns: table => new
                {
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    actor_subject = table.Column<string>(type: "text", nullable: false),
                    certificate_thumbprint = table.Column<string>(type: "text", nullable: false),
                    product_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    state_reason = table.Column<string>(type: "text", nullable: true),
                    requested_by = table.Column<string>(type: "text", nullable: false),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client", x => x.client_id);
                    table.CheckConstraint("ck_client_state", "state IN ('REQUESTED', 'APPROVED', 'SUSPENDED', 'REVOKED')");
                });

            migrationBuilder.CreateTable(
                name: "partner",
                schema: "chn",
                columns: table => new
                {
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_code = table.Column<string>(type: "text", nullable: false),
                    legal_name = table.Column<string>(type: "text", nullable: false),
                    country_code = table.Column<string>(type: "char(2)", nullable: false),
                    producer_codes = table.Column<string[]>(type: "text[]", nullable: false),
                    contact_email = table.Column<string>(type: "text", nullable: true),
                    state = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner", x => x.partner_id);
                    table.CheckConstraint("ck_partner_state", "state IN ('ACTIVE', 'SUSPENDED')");
                });

            migrationBuilder.CreateTable(
                name: "webhook_delivery",
                schema: "chn",
                columns: table => new
                {
                    delivery_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_status_code = table.Column<int>(type: "integer", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    next_attempt_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    delivered_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webhook_delivery", x => x.delivery_id);
                    table.CheckConstraint("ck_webhook_delivery_state", "state IN ('PENDING', 'DELIVERED', 'FAILED', 'DEAD')");
                });

            migrationBuilder.CreateTable(
                name: "webhook_subscription",
                schema: "chn",
                columns: table => new
                {
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    endpoint = table.Column<string>(type: "text", nullable: false),
                    event_types = table.Column<string[]>(type: "text[]", nullable: false),
                    secret = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    verified_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webhook_subscription", x => x.subscription_id);
                    table.CheckConstraint("ck_webhook_subscription_state", "state IN ('PENDING_VERIFICATION', 'ACTIVE', 'PAUSED')");
                });

            migrationBuilder.CreateIndex(
                name: "ux_api_product_code",
                schema: "chn",
                table: "api_product",
                columns: new[] { "legal_entity_id", "code", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_client_partner",
                schema: "chn",
                table: "client",
                columns: new[] { "legal_entity_id", "partner_id" });

            migrationBuilder.CreateIndex(
                name: "ux_client_subject",
                schema: "chn",
                table: "client",
                columns: new[] { "legal_entity_id", "actor_subject" },
                unique: true,
                filter: "state <> 'REVOKED'");

            migrationBuilder.CreateIndex(
                name: "ux_partner_code",
                schema: "chn",
                table: "partner",
                columns: new[] { "legal_entity_id", "partner_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_webhook_delivery_due",
                schema: "chn",
                table: "webhook_delivery",
                columns: new[] { "state", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ux_webhook_delivery_event",
                schema: "chn",
                table: "webhook_delivery",
                columns: new[] { "subscription_id", "event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_webhook_subscription_client",
                schema: "chn",
                table: "webhook_subscription",
                columns: new[] { "legal_entity_id", "client_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "api_product",
                schema: "chn");

            migrationBuilder.DropTable(
                name: "client",
                schema: "chn");

            migrationBuilder.DropTable(
                name: "partner",
                schema: "chn");

            migrationBuilder.DropTable(
                name: "webhook_delivery",
                schema: "chn");

            migrationBuilder.DropTable(
                name: "webhook_subscription",
                schema: "chn");
        }
    }
}
