using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Rating.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LegacyRatings : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "legacy_rating",
                schema: "rat",
                columns: table => new
                {
                    legacy_rating_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_key = table.Column<string>(type: "text", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    product_code = table.Column<string>(type: "text", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false),
                    rated_on = table.Column<DateOnly>(type: "date", nullable: true),
                    legacy_premium = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    legacy_tax_total = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    coverages = table.Column<string>(type: "jsonb", nullable: false),
                    factors = table.Column<string>(type: "jsonb", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    origin = table.Column<string>(type: "text", nullable: false),
                    imported_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    imported_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_rating", x => x.legacy_rating_id);
                    table.CheckConstraint("ck_legacy_rating_origin", "origin = 'MIGRATION'");
                    table.CheckConstraint("ck_legacy_rating_premium", "legacy_premium >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_legacy_rating_batch",
                schema: "rat",
                table: "legacy_rating",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_legacy_rating_policy",
                schema: "rat",
                table: "legacy_rating",
                column: "policy_id");

            migrationBuilder.CreateIndex(
                name: "ux_legacy_rating_source",
                schema: "rat",
                table: "legacy_rating",
                columns: new[] { "legal_entity_id", "source_key" },
                unique: true);

            // Reversal of a migrated legacy rating (D-SL6-05): the app role has no DELETE grant. This SECURITY DEFINER function (runs as the
            // table owner) deletes one MIGRATION record under its row lock.
            migrationBuilder.Sql("""
                CREATE FUNCTION rat.reverse_legacy_rating(p_id uuid) RETURNS boolean
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, rat AS $$
                BEGIN
                    PERFORM 1 FROM rat.legacy_rating WHERE legacy_rating_id = p_id AND origin = 'MIGRATION' FOR UPDATE;
                    IF NOT FOUND THEN RETURN false; END IF;
                    DELETE FROM rat.legacy_rating WHERE legacy_rating_id = p_id;
                    RETURN true;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS rat.reverse_legacy_rating(uuid);");

            migrationBuilder.DropTable(
                name: "legacy_rating",
                schema: "rat");
        }
    }
}
