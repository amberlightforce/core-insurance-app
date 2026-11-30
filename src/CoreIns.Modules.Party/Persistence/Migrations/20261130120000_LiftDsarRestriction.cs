using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Party.Persistence.Migrations
{
    /// <summary>
    /// BO-PTY-14: <c>pty.Dsar.liftRestriction</c>. The app role has no DELETE grant on <c>pty.dsar_restriction</c>, so a SECURITY DEFINER
    /// function (runs as the table owner) removes the subject's restrictions and returns the classes it lifted. A restriction written because an
    /// erase request met a retention obligation (reason <c>erase request: retained</c>) is kept until its retention end (an ISO date) has passed;
    /// <c>UNSET_F404</c> never ends. No table changes: the model snapshot is unchanged.
    /// </summary>
    [DbContext(typeof(PartyDbContext))]
    [Migration("20261130120000_LiftDsarRestriction")]
    public partial class LiftDsarRestriction : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("""
                CREATE FUNCTION pty.lift_dsar_restriction(p_party uuid, p_today text) RETURNS text[]
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pty AS $$
                DECLARE lifted text[];
                BEGIN
                    WITH removed AS (
                        DELETE FROM pty.dsar_restriction
                         WHERE party_id = p_party
                           AND NOT (reason = 'erase request: retained' AND (retention_end = 'UNSET_F404' OR retention_end > p_today))
                        RETURNING record_class)
                    SELECT COALESCE(array_agg(record_class ORDER BY record_class), '{}') INTO lifted FROM removed;
                    RETURN lifted;
                END $$;
                """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS pty.lift_dsar_restriction(uuid, text);");
    }
}
