using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CoreIns.Platform.Persistence.Migrations;

/// <summary>BO-PLT-09: number reservations and voids, job runs and job schedules (hand-written; runtime access is SQL in <c>NumberOperations</c> and <c>JobStore</c>).</summary>
[DbContext(typeof(PlatformDbContext))]
[Microsoft.EntityFrameworkCore.Migrations.Migration("20261129120000_NumberingAndJobsOperations")]
public sealed class NumberingAndJobsOperations : Microsoft.EntityFrameworkCore.Migrations.Migration
{
    /// <inheritdoc />
    protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE plt.number_reservation (
          reservation_id uuid PRIMARY KEY,
          legal_entity text NOT NULL,
          identifier_type text NOT NULL,
          series_id text NOT NULL,
          kind text NOT NULL CHECK (kind IN ('Range', 'Legacy')),
          first_sequence bigint NOT NULL CHECK (first_sequence >= 1),
          last_sequence bigint NOT NULL CHECK (last_sequence >= first_sequence),
          number_count integer NOT NULL CHECK (number_count >= 1),
          legacy_numbers text[] NULL,
          reserved_by text NOT NULL,
          reserved_at timestamptz NOT NULL
        );
        CREATE INDEX ix_number_reservation_series ON plt.number_reservation (legal_entity, identifier_type, series_id, first_sequence);

        CREATE TABLE plt.number_void (
          legal_entity text NOT NULL,
          identifier_type text NOT NULL,
          series_id text NOT NULL,
          sequence bigint NOT NULL CHECK (sequence >= 1),
          number_value text NOT NULL,
          reason text NOT NULL,
          voided_by text NOT NULL,
          voided_at timestamptz NOT NULL,
          CONSTRAINT pk_number_void PRIMARY KEY (legal_entity, identifier_type, series_id, sequence)
        );

        CREATE TABLE plt.job_run (
          run_id uuid PRIMARY KEY,
          job_code text NOT NULL,
          trigger text NOT NULL CHECK (trigger IN ('Manual', 'Schedule')),
          status text NOT NULL CHECK (status IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled')),
          requested_by text NOT NULL,
          queued_at timestamptz NOT NULL,
          started_at timestamptz NULL,
          finished_at timestamptz NULL,
          error text NULL,
          scheduler_job_id text NULL
        );
        CREATE INDEX ix_job_run_history ON plt.job_run (queued_at DESC, run_id DESC);
        CREATE INDEX ix_job_run_code ON plt.job_run (job_code, status);

        CREATE TABLE plt.job_schedule (
          job_code text PRIMARY KEY,
          cron text NOT NULL,
          enabled boolean NOT NULL,
          updated_by text NOT NULL,
          updated_at timestamptz NOT NULL
        );
        """);

    /// <inheritdoc />
    protected override void Down(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE plt.job_schedule; DROP TABLE plt.job_run; DROP TABLE plt.number_void; DROP TABLE plt.number_reservation;");
}
