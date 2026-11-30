using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Work.Persistence.Migrations
{
    /// <summary>
    /// Seeds the claim diary queue and pattern (BO-CLM-12): data only, the model is unchanged. Mirrors <c>WorkCatalog.SeedQueues</c> / <c>SeedPatterns</c>.
    /// An admin edit made before this runs is never overwritten.
    /// </summary>
    [DbContext(typeof(WorkDbContext))]
    [Migration("20261129120000_SeedClaimDiaryPattern")]
    public partial class SeedClaimDiaryPattern : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO wrk.queue (code, title, roles) VALUES
                ('CLM-DIARY', 'Claims diary', 'Staff.ClaimsHandler,Staff.ClaimsManager,Platform.Admin')
                ON CONFLICT (code) DO NOTHING;
                """);
            migrationBuilder.Sql("""
                INSERT INTO wrk.activity_pattern (code, version, title, category, priority, queue_code, sla_policy, target_minutes, escalation_minutes, gate_blocking, raising_modules, active) VALUES
                ('WRK-CLM-DIARY', '1', 'Claim diary follow-up', 'REVIEW', 'NORMAL', 'CLM-DIARY', 'WRK-SLA-CLM-DIARY', 4320, 7200, false, 'CLM', true)
                ON CONFLICT (code) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM wrk.activity_pattern WHERE code = 'WRK-CLM-DIARY';");
            migrationBuilder.Sql("DELETE FROM wrk.queue WHERE code = 'CLM-DIARY';");
        }
    }
}
