using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Data.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DataAccumulationColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "postcode_area",
                schema: "rpt_conformed",
                table: "fact_policy_term",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "sum_insured",
                schema: "rpt_conformed",
                table: "fact_policy_term",
                type: "numeric(20,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sum_insured_currency",
                schema: "rpt_conformed",
                table: "fact_policy_term",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "postcode_area",
                schema: "rpt_conformed",
                table: "fact_policy_term");

            migrationBuilder.DropColumn(
                name: "sum_insured",
                schema: "rpt_conformed",
                table: "fact_policy_term");

            migrationBuilder.DropColumn(
                name: "sum_insured_currency",
                schema: "rpt_conformed",
                table: "fact_policy_term");
        }
    }
}
