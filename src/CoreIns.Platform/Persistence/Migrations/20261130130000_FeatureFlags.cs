using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CoreIns.Platform.Persistence.Migrations;

/// <summary>BO-PLT-10: feature flag values by legal entity and role (hand-written; runtime access is set-based SQL). '*' means every legal entity or role.</summary>
[DbContext(typeof(PlatformDbContext))]
[Migration("20261130130000_FeatureFlags")]
public sealed class FeatureFlags : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE plt.feature_flag (
          flag_key text NOT NULL CHECK (flag_key ~ '^[A-Za-z][A-Za-z0-9._-]{0,127}$'),
          legal_entity text NOT NULL DEFAULT '*' CHECK (legal_entity = '*' OR legal_entity ~ '^[A-Z0-9][A-Z0-9_-]{0,63}$'),
          role text NOT NULL DEFAULT '*' CHECK (role = '*' OR role ~ '^[A-Za-z][A-Za-z0-9._-]{0,127}$'),
          value boolean NOT NULL,
          version bigint NOT NULL CHECK (version >= 1),
          reason text NULL,
          updated_by_kind text NOT NULL,
          updated_by_id text NOT NULL,
          updated_at timestamptz NOT NULL,
          PRIMARY KEY (flag_key, legal_entity, role)
        );
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE plt.feature_flag;");
}
