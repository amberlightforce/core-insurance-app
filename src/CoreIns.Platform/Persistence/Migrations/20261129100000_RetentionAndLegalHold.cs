using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CoreIns.Platform.Persistence.Migrations;

/// <summary>BO-PLT-07: retention catalogue, legal holds and erasure runs (hand-written; runtime access is SQL in <c>RetentionStore</c>).</summary>
[DbContext(typeof(PlatformDbContext))]
[Microsoft.EntityFrameworkCore.Migrations.Migration("20261129100000_RetentionAndLegalHold")]
public sealed class RetentionAndLegalHold : Microsoft.EntityFrameworkCore.Migrations.Migration
{
    /// <inheritdoc />
    protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE plt.retention_dataset (
          dataset_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          module text NOT NULL,
          record_class text NOT NULL,
          description text NULL,
          personal_data boolean NOT NULL,
          rc_code text NULL,
          jurisdiction text NULL,
          retention_period text NULL,
          legal_status text NOT NULL DEFAULT 'Unverified' CHECK (legal_status IN ('Unverified', 'Verified')),
          legal_source text NULL,
          registered_by text NOT NULL,
          registered_at timestamptz NOT NULL,
          updated_at timestamptz NOT NULL,
          CONSTRAINT uq_retention_dataset UNIQUE (legal_entity, module, record_class)
        );
        CREATE INDEX ix_retention_dataset_rc ON plt.retention_dataset (legal_entity, rc_code, jurisdiction);

        CREATE TABLE plt.legal_hold (
          hold_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          party_id uuid NULL,
          object_type text NULL,
          object_id text NULL,
          reason text NOT NULL,
          case_reference text NULL,
          status text NOT NULL CHECK (status IN ('Active', 'Released')),
          applied_by text NOT NULL,
          applied_at timestamptz NOT NULL,
          released_by text NULL,
          released_at timestamptz NULL,
          release_reason text NULL,
          CONSTRAINT ck_legal_hold_target CHECK ((party_id IS NOT NULL) <> (object_type IS NOT NULL AND object_id IS NOT NULL))
        );
        CREATE INDEX ix_legal_hold_party ON plt.legal_hold (party_id) WHERE status = 'Active';
        CREATE INDEX ix_legal_hold_object ON plt.legal_hold (object_type, object_id) WHERE status = 'Active';

        CREATE TABLE plt.retention_run (
          run_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          kind text NOT NULL CHECK (kind IN ('Erasure')),
          status text NOT NULL CHECK (status IN ('Completed', 'Held', 'DryRun')),
          dry_run boolean NOT NULL,
          case_id uuid NULL,
          started_at timestamptz NOT NULL,
          modules int NOT NULL DEFAULT 0,
          erased int NOT NULL DEFAULT 0,
          anonymised int NOT NULL DEFAULT 0,
          restricted int NOT NULL DEFAULT 0,
          not_held int NOT NULL DEFAULT 0,
          not_built int NOT NULL DEFAULT 0,
          triggered_by text NOT NULL
        );
        CREATE INDEX ix_retention_run_started ON plt.retention_run (legal_entity, started_at DESC, run_id DESC);
        """);

    /// <inheritdoc />
    protected override void Down(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE plt.retention_run; DROP TABLE plt.legal_hold; DROP TABLE plt.retention_dataset;");
}
