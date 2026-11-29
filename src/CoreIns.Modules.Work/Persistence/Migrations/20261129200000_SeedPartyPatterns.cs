using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Work.Persistence.Migrations
{
    /// <summary>
    /// Seeds the PTY life-event and policy-move patterns (BO-PTY-13): data only, the model is unchanged. Mirrors <c>WorkCatalog.SeedPatterns</c>;
    /// an admin edit made before this runs is never overwritten.
    /// </summary>
    [DbContext(typeof(WorkDbContext))]
    [Migration("20261129200000_SeedPartyPatterns")]
    public partial class SeedPartyPatterns : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO wrk.activity_pattern (code, version, title, category, priority, queue_code, sla_policy, target_minutes, escalation_minutes, gate_blocking, raising_modules, active) VALUES
                ('WRK-PTY-LIFE-EVENT', '1', 'Follow up a customer life event', 'REVIEW', 'NORMAL', 'PSR', 'WRK-SLA-PSR', 4320, 7200, false, 'PTY', true),
                ('WRK-PTY-POLICY-MOVE', '1', 'Move policies to another account', 'REVIEW', 'NORMAL', 'PSR', 'WRK-SLA-PSR', 4320, 7200, false, 'PTY', true)
                ON CONFLICT (code) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM wrk.activity_pattern WHERE code IN ('WRK-PTY-LIFE-EVENT','WRK-PTY-POLICY-MOVE');");
        }
    }
}
