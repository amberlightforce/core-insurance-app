using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Work.Persistence.Migrations
{
    /// <summary>
    /// Seeds the claims SIU queue and pattern (BO-CLM-11): data only, the model is unchanged. Mirrors <c>WorkCatalog.SeedQueues</c> / <c>SeedPatterns</c>.
    /// An admin edit made before this runs is never overwritten.
    /// </summary>
    [DbContext(typeof(WorkDbContext))]
    [Migration("20261130040000_SeedClaimSiuPattern")]
    public partial class SeedClaimSiuPattern : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO wrk.queue (code, title, roles) VALUES
                ('CLM-SIU', 'Claims SIU', 'Staff.ClaimsManager,Platform.Admin')
                ON CONFLICT (code) DO NOTHING;
                """);
            migrationBuilder.Sql("""
                INSERT INTO wrk.activity_pattern (code, version, title, category, priority, queue_code, sla_policy, target_minutes, escalation_minutes, gate_blocking, raising_modules, active) VALUES
                ('WRK-CLM-SIU', '1', 'Review a claim referred to SIU', 'REVIEW', 'HIGH', 'CLM-SIU', 'WRK-SLA-CLM-SIU', 2880, 7200, false, 'CLM', true)
                ON CONFLICT (code) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM wrk.activity_pattern WHERE code = 'WRK-CLM-SIU';");
            migrationBuilder.Sql("DELETE FROM wrk.queue WHERE code = 'CLM-SIU';");
        }
    }
}
