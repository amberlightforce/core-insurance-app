using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CoreIns.Platform.Persistence.Migrations;

/// <summary>
/// BO-PLT-11: migration imports of users, role assignments, authority grants and identity invitations (hand-written; runtime access is SQL).
/// Adds the Invited user status, the legacy cross-reference (idempotency by legacy key) and the stores of imported authority grants and invitations.
/// </summary>
[DbContext(typeof(PlatformDbContext))]
[Migration("20261203100000_MigrationImports")]
public sealed class MigrationImports : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE plt.user_profile DROP CONSTRAINT IF EXISTS user_profile_status_check;
        ALTER TABLE plt.user_profile ADD CONSTRAINT user_profile_status_check CHECK (status IN ('Invited', 'Active', 'Suspended', 'Disabled'));

        CREATE TABLE plt.migration_xref (
          legal_entity text NOT NULL,
          kind text NOT NULL CHECK (kind IN ('Users', 'RoleAssignments', 'AuthorityGrants', 'IdentityInvitations')),
          legacy_key text NOT NULL CHECK (length(legacy_key) BETWEEN 1 AND 200),
          batch_id uuid NOT NULL,
          core_id uuid NOT NULL,
          status text NOT NULL CHECK (status IN ('Loaded', 'PendingApproval', 'Rejected')),
          approval_request_id uuid NULL,
          content_hash text NOT NULL,
          created_at timestamptz NOT NULL,
          updated_at timestamptz NOT NULL,
          PRIMARY KEY (legal_entity, kind, legacy_key)
        );
        CREATE INDEX ix_migration_xref_batch ON plt.migration_xref (batch_id);

        CREATE TABLE plt.imported_authority_grant (
          grant_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          batch_id uuid NOT NULL,
          legacy_key text NOT NULL,
          authority_type text NOT NULL,
          role text NULL,
          user_id uuid NULL,
          valid_from timestamptz NULL,
          valid_to timestamptz NULL,
          limits jsonb NOT NULL,
          business_owner uuid NOT NULL,
          status text NOT NULL CHECK (status IN ('Staged', 'Active')),
          approval_request_id uuid NULL,
          created_at timestamptz NOT NULL,
          activated_at timestamptz NULL,
          CONSTRAINT ck_imported_grant_grantee CHECK ((role IS NULL) <> (user_id IS NULL))
        );
        CREATE INDEX ix_imported_authority_grant_batch ON plt.imported_authority_grant (batch_id);
        CREATE INDEX ix_imported_authority_grant_approval ON plt.imported_authority_grant (approval_request_id);

        CREATE TABLE plt.identity_invitation (
          invitation_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          batch_id uuid NOT NULL,
          legacy_key text NOT NULL,
          party_id text NOT NULL,
          party_kind text NOT NULL CHECK (party_kind IN ('PARTY', 'INTERMEDIARY')),
          contact_kind text NOT NULL CHECK (contact_kind IN ('EMAIL', 'PHONE')),
          contact_hash text NOT NULL,
          contact_masked text NOT NULL,
          population text NOT NULL,
          scope text NULL,
          wave integer NOT NULL CHECK (wave >= 1),
          status text NOT NULL CHECK (status IN ('Pending', 'Sent', 'Accepted', 'Expired')),
          expires_at timestamptz NOT NULL,
          created_by text NOT NULL,
          created_at timestamptz NOT NULL,
          UNIQUE (legal_entity, legacy_key)
        );
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "DROP TABLE plt.identity_invitation; DROP TABLE plt.imported_authority_grant; DROP TABLE plt.migration_xref;");
}
