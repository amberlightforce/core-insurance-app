using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Work.Persistence.Migrations
{
    /// <summary>
    /// Seeds the billing operations queue and the account-current dispute pattern (BO-BIL-15b): data only, the model is unchanged.
    /// Mirrors <c>WorkCatalog.SeedQueues</c> / <c>SeedPatterns</c>. An admin edit made before this runs is never overwritten.
    /// </summary>
    [DbContext(typeof(WorkDbContext))]
    [Migration("20261130120000_SeedAccountCurrentPattern")]
    public partial class SeedAccountCurrentPattern : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO wrk.queue (code, title, roles) VALUES
                ('BIL-OPS', 'Billing operations', 'Staff.Billing,Staff.BillingManager,Platform.Admin')
                ON CONFLICT (code) DO NOTHING;
                """);
            migrationBuilder.Sql("""
                INSERT INTO wrk.activity_pattern (code, version, title, category, priority, queue_code, sla_policy, target_minutes, escalation_minutes, gate_blocking, raising_modules, active) VALUES
                ('WRK-BIL-ACCOUNT-CURRENT-DISPUTE', '1', 'Review an intermediary''s dispute of a statement', 'REVIEW', 'NORMAL', 'BIL-OPS', 'WRK-SLA-BIL-OPS', 4320, 7200, false, 'BIL', true)
                ON CONFLICT (code) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM wrk.activity_pattern WHERE code = 'WRK-BIL-ACCOUNT-CURRENT-DISPUTE';");
            migrationBuilder.Sql("DELETE FROM wrk.queue WHERE code = 'BIL-OPS';");
        }
    }
}
