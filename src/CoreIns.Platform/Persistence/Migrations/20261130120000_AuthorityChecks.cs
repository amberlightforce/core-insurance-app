using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CoreIns.Platform.Persistence.Migrations;

/// <summary>BO-PLT-03: stored authority checks that can be attached to an executed decision (hand-written; runtime access is SQL in <c>AuthorityOperations</c>).</summary>
[DbContext(typeof(PlatformDbContext))]
[Microsoft.EntityFrameworkCore.Migrations.Migration("20261130120000_AuthorityChecks")]
public sealed class AuthorityChecks : Microsoft.EntityFrameworkCore.Migrations.Migration
{
    /// <inheritdoc />
    protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE plt.authority_check (
          check_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          authority_type text NOT NULL,
          actor_kind text NOT NULL,
          actor_id text NOT NULL,
          requested_by_kind text NOT NULL,
          requested_by_id text NOT NULL,
          decision text NOT NULL CHECK (decision IN ('ALLOW', 'REFER', 'DENY')),
          reason_code text NOT NULL,
          source_grant text NULL,
          object_module text NULL,
          object_type text NULL,
          object_id text NULL,
          valid_at timestamptz NOT NULL,
          checked_at timestamptz NOT NULL,
          decision_module text NULL,
          decision_type text NULL,
          decision_id text NULL,
          attached_at timestamptz NULL
        );
        CREATE INDEX ix_authority_check_checked ON plt.authority_check (checked_at);
        """);

    /// <inheritdoc />
    protected override void Down(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE plt.authority_check;");
}
