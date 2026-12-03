using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CoreIns.Platform.Persistence.Migrations;

/// <summary>
/// BO-PLT-06: external users with their invitations and links, time-boxed privileged access, and agent scope grants and delegations
/// (hand-written; runtime access is SQL in <c>IdentityAccessStore</c>). The privileged-access table guards its own state machine in the
/// database (pitfall 47): a request is approved only by a second person, the window is derived from the approval, and an ended
/// elevation never comes back.
/// </summary>
[DbContext(typeof(PlatformDbContext))]
[Microsoft.EntityFrameworkCore.Migrations.Migration("20261203100000_ExternalUsersPrivilegedAccess")]
public sealed class ExternalUsersPrivilegedAccess : Microsoft.EntityFrameworkCore.Migrations.Migration
{
    /// <inheritdoc />
    protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE plt.external_user (
          external_user_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          external_oid text NOT NULL CHECK (length(external_oid) BETWEEN 1 AND 200),
          display_name text NULL CHECK (display_name IS NULL OR length(display_name) BETWEEN 1 AND 200),
          status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Disabled')),
          created_at timestamptz NOT NULL,
          updated_at timestamptz NOT NULL,
          CONSTRAINT uq_external_user_oid UNIQUE (legal_entity, external_oid)
        );

        CREATE TABLE plt.external_invitation (
          invitation_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          kind text NOT NULL CHECK (kind IN ('Register', 'Recover')),
          code_hash text NOT NULL,
          party_ref text NULL,
          intermediary_ref text NULL,
          contact_point text NULL,
          roles text[] NOT NULL,
          scope text NULL,
          external_user_id uuid NULL REFERENCES plt.external_user (external_user_id),
          reason text NULL,
          status text NOT NULL CHECK (status IN ('Pending', 'Redeemed')),
          created_by text NOT NULL,
          created_at timestamptz NOT NULL,
          expires_at timestamptz NOT NULL,
          redeemed_at timestamptz NULL,
          redeemed_by text NULL,
          CONSTRAINT uq_external_invitation_code UNIQUE (code_hash),
          CONSTRAINT ck_external_invitation_target CHECK (
            (kind = 'Register' AND ((party_ref IS NOT NULL) <> (intermediary_ref IS NOT NULL)) AND cardinality(roles) > 0)
            OR (kind = 'Recover' AND external_user_id IS NOT NULL)),
          CONSTRAINT ck_external_invitation_redeemed CHECK ((status = 'Redeemed') = (redeemed_at IS NOT NULL AND redeemed_by IS NOT NULL)),
          CONSTRAINT ck_external_invitation_expiry CHECK (expires_at > created_at)
        );

        CREATE TABLE plt.external_user_link (
          link_id uuid PRIMARY KEY,
          external_user_id uuid NOT NULL REFERENCES plt.external_user (external_user_id),
          party_ref text NULL,
          intermediary_ref text NULL,
          roles text[] NOT NULL,
          scope text NULL,
          invitation_id uuid NOT NULL REFERENCES plt.external_invitation (invitation_id),
          linked_at timestamptz NOT NULL,
          CONSTRAINT uq_external_user_link_invitation UNIQUE (invitation_id),
          CONSTRAINT ck_external_user_link_target CHECK ((party_ref IS NOT NULL) <> (intermediary_ref IS NOT NULL))
        );
        CREATE INDEX ix_external_user_link_user ON plt.external_user_link (external_user_id);

        CREATE TABLE plt.privileged_access (
          access_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          role text NOT NULL CHECK (length(role) BETWEEN 1 AND 128),
          reason text NOT NULL CHECK (length(reason) BETWEEN 1 AND 1024),
          duration_minutes integer NOT NULL CHECK (duration_minutes BETWEEN 1 AND 1440),
          status text NOT NULL CHECK (status IN ('Requested', 'Approved', 'Rejected', 'Revoked', 'Expired')),
          requested_by text NOT NULL,
          requested_at timestamptz NOT NULL,
          approved_by text NULL,
          approved_at timestamptz NULL,
          starts_at timestamptz NULL,
          expires_at timestamptz NULL,
          ended_at timestamptz NULL,
          ended_by text NULL,
          end_reason text NULL,
          use_count integer NOT NULL DEFAULT 0,
          last_used_at timestamptz NULL,
          CONSTRAINT ck_privileged_access_second_person CHECK (approved_by IS NULL OR lower(approved_by) <> lower(requested_by)),
          CONSTRAINT ck_privileged_access_window CHECK (
            status NOT IN ('Approved')
            OR (approved_by IS NOT NULL AND approved_at IS NOT NULL AND starts_at IS NOT NULL AND expires_at IS NOT NULL AND expires_at > starts_at))
        );
        CREATE UNIQUE INDEX uq_privileged_access_open ON plt.privileged_access (legal_entity, lower(requested_by), role) WHERE status IN ('Requested', 'Approved');
        CREATE INDEX ix_privileged_access_active ON plt.privileged_access (legal_entity, lower(requested_by)) WHERE status = 'Approved';

        CREATE FUNCTION plt.privileged_access_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NEW.access_id <> OLD.access_id OR NEW.legal_entity <> OLD.legal_entity OR NEW.role <> OLD.role OR NEW.reason <> OLD.reason
             OR NEW.duration_minutes <> OLD.duration_minutes OR NEW.requested_by <> OLD.requested_by OR NEW.requested_at <> OLD.requested_at THEN
            RAISE EXCEPTION 'privileged access request content is frozen' USING ERRCODE = '23514';
          END IF;
          IF NEW.status <> OLD.status THEN
            IF NOT ((OLD.status = 'Requested' AND NEW.status IN ('Approved', 'Rejected', 'Expired'))
                 OR (OLD.status = 'Approved' AND NEW.status IN ('Revoked', 'Expired'))) THEN
              RAISE EXCEPTION 'privileged access cannot go from % to %', OLD.status, NEW.status USING ERRCODE = '23514';
            END IF;
            IF NEW.status = 'Approved' THEN
              IF NEW.approved_by IS NULL OR lower(NEW.approved_by) = lower(NEW.requested_by) THEN
                RAISE EXCEPTION 'privileged access needs a second person' USING ERRCODE = '23514';
              END IF;
              IF NEW.starts_at <> NEW.approved_at OR NEW.expires_at <> NEW.approved_at + NEW.duration_minutes * interval '1 minute' THEN
                RAISE EXCEPTION 'privileged access window must follow the approval and the requested duration' USING ERRCODE = '23514';
              END IF;
            END IF;
          ELSIF OLD.status <> 'Approved' THEN
            IF NEW IS DISTINCT FROM OLD THEN
              RAISE EXCEPTION 'a % privileged access cannot change', OLD.status USING ERRCODE = '23514';
            END IF;
          ELSIF NEW.approved_by IS DISTINCT FROM OLD.approved_by OR NEW.approved_at IS DISTINCT FROM OLD.approved_at
             OR NEW.starts_at IS DISTINCT FROM OLD.starts_at OR NEW.expires_at IS DISTINCT FROM OLD.expires_at THEN
            RAISE EXCEPTION 'an approved window cannot be extended or moved' USING ERRCODE = '23514';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER trg_privileged_access_guard BEFORE UPDATE ON plt.privileged_access
          FOR EACH ROW EXECUTE FUNCTION plt.privileged_access_guard();

        CREATE TABLE plt.agent_scope_grant (
          grant_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          client_id text NOT NULL CHECK (length(client_id) BETWEEN 1 AND 128),
          scope text NOT NULL CHECK (length(scope) BETWEEN 1 AND 128),
          granted_by text NOT NULL,
          granted_at timestamptz NOT NULL,
          CONSTRAINT uq_agent_scope_grant UNIQUE (legal_entity, client_id, scope)
        );

        CREATE TABLE plt.agent_delegation (
          delegation_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          client_id text NOT NULL,
          subject_user_id uuid NOT NULL REFERENCES plt.user_profile (user_id),
          scopes text[] NOT NULL CHECK (cardinality(scopes) > 0),
          issued_at timestamptz NOT NULL,
          expires_at timestamptz NOT NULL,
          CONSTRAINT ck_agent_delegation_expiry CHECK (expires_at > issued_at)
        );
        CREATE INDEX ix_agent_delegation_client ON plt.agent_delegation (legal_entity, client_id);
        """);

    /// <inheritdoc />
    protected override void Down(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "DROP TABLE plt.agent_delegation; DROP TABLE plt.agent_scope_grant; DROP TABLE plt.privileged_access; DROP FUNCTION plt.privileged_access_guard();"
        + " DROP TABLE plt.external_user_link; DROP TABLE plt.external_invitation; DROP TABLE plt.external_user;");
}
