using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Billing.Persistence.Migrations
{
    /// <summary>BO-BIL-02: the TERM_MOVED ledger rules and the guarded invoice re-point. Data and functions only: no model change.</summary>
    [DbContext(typeof(BillingDbContext))]
    [Migration("20261129230000_TermMoves")]
    public partial class TermMoves : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(TermMoveSql.Up);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(TermMoveSql.Down);
    }
}
