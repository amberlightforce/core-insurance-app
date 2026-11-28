using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Claims.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FsPartialCollection : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "collected_amount",
                schema: "clm",
                table: "fs_statement_line",
                type: "numeric(19,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "collected_allocation_ids",
                schema: "clm",
                table: "fs_statement",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<decimal>(
                name: "collected_amount",
                schema: "clm",
                table: "fs_statement",
                type: "numeric(19,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddCheckConstraint(
                name: "ck_fs_statement_collected",
                schema: "clm",
                table: "fs_statement",
                sql: "collected_amount >= 0 AND collected_amount <= net_amount");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_fs_statement_collected",
                schema: "clm",
                table: "fs_statement");

            migrationBuilder.DropColumn(
                name: "collected_amount",
                schema: "clm",
                table: "fs_statement_line");

            migrationBuilder.DropColumn(
                name: "collected_allocation_ids",
                schema: "clm",
                table: "fs_statement");

            migrationBuilder.DropColumn(
                name: "collected_amount",
                schema: "clm",
                table: "fs_statement");
        }
    }
}
