using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Rating.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GoldenSuites : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "golden_case",
                schema: "rat",
                columns: table => new
                {
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_code = table.Column<string>(type: "text", nullable: false),
                    suite = table.Column<string>(type: "text", nullable: false),
                    case_code = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    risk_input = table.Column<string>(type: "jsonb", nullable: false),
                    coverage = table.Column<string>(type: "text", nullable: false),
                    basis_date = table.Column<DateOnly>(type: "date", nullable: false),
                    expected_premium = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    baseline_version = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_golden_case", x => x.case_id);
                    table.CheckConstraint("ck_golden_case_premium", "expected_premium >= 0");
                });

            migrationBuilder.CreateTable(
                name: "golden_run",
                schema: "rat",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    artefact_hash = table.Column<string>(type: "char(64)", nullable: false),
                    product_code = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    results = table.Column<string>(type: "jsonb", nullable: false),
                    run_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    run_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_golden_run", x => x.run_id);
                    table.CheckConstraint("ck_golden_run_outcome", "outcome IN ('PASSED', 'FAILED')");
                    table.ForeignKey(
                        name: "fk_golden_run_artifact",
                        column: x => x.artefact_hash,
                        principalSchema: "rat",
                        principalTable: "rating_artifact",
                        principalColumn: "artefact_hash",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "golden_rebaseline",
                schema: "rat",
                columns: table => new
                {
                    rebaseline_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    artefact_hash = table.Column<string>(type: "char(64)", nullable: false),
                    product_code = table.Column<string>(type: "text", nullable: false),
                    proposals = table.Column<string>(type: "jsonb", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    payload_hash = table.Column<string>(type: "char(64)", nullable: false),
                    approval_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    requested_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    requested_by = table.Column<string>(type: "text", nullable: false),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_golden_rebaseline", x => x.rebaseline_id);
                    table.CheckConstraint("ck_golden_rebaseline_status", "status IN ('PENDING', 'APPLIED', 'REJECTED')");
                    table.ForeignKey(
                        name: "fk_golden_rebaseline_run",
                        column: x => x.run_id,
                        principalSchema: "rat",
                        principalTable: "golden_run",
                        principalColumn: "run_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_golden_case_product",
                schema: "rat",
                table: "golden_case",
                column: "product_code");

            migrationBuilder.CreateIndex(
                name: "ux_golden_case_suite_code",
                schema: "rat",
                table: "golden_case",
                columns: new[] { "suite", "case_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_golden_rebaseline_product_status",
                schema: "rat",
                table: "golden_rebaseline",
                columns: new[] { "product_code", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_golden_rebaseline_run_id",
                schema: "rat",
                table: "golden_rebaseline",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "ix_golden_run_artifact",
                schema: "rat",
                table: "golden_run",
                column: "artefact_hash");

            // Seed (BO-RAT-07): six golden cases of the illustrative MOTOR-GR tariff, the numbers pinned by RatingEngineTests (D-SLC-04: test data, not a tariff).
            migrationBuilder.Sql(
                """
                INSERT INTO rat.golden_case (case_id, product_code, suite, case_code, description, risk_input, coverage, basis_date, expected_premium, baseline_version, updated_at, updated_by)
                VALUES
                ('0192f0c4-7007-7000-8000-000000000001', 'MOTOR-GR', 'MOTOR-GR-CORE', 'BASE-MTPL', 'Base MTPL: 1400 cc, driver 41, no claims (135.00 x 1.0000 x 0.9000)', '{"vehicle":{"elementId":"veh-1","registrationNumber":"YAA1234","firstRegistrationYear":2020,"engineCapacityCc":1400,"vehicleValue":"15000.00","usage":"PRIVATE"},"driver":{"elementId":"drv-1","dateOfBirth":"1985-06-15","claimsLast5Years":0},"coverages":["MTPL"]}'::jsonb, 'MTPL', DATE '2026-11-01', 121.50, 1, now(), 'migration:BO-RAT-07'),
                ('0192f0c4-7007-7000-8000-000000000002', 'MOTOR-GR', 'MOTOR-GR-CORE', 'BASE-OWN-DAMAGE', 'Base own damage: 15,000 x 0.0210 x 0.9000, 6-year-old car', '{"vehicle":{"elementId":"veh-1","registrationNumber":"YAA1234","firstRegistrationYear":2020,"engineCapacityCc":1400,"vehicleValue":"15000.00","usage":"PRIVATE"},"driver":{"elementId":"drv-1","dateOfBirth":"1985-06-15","claimsLast5Years":0},"coverages":["OWN-DAMAGE"]}'::jsonb, 'OWN-DAMAGE', DATE '2026-11-01', 283.50, 1, now(), 'migration:BO-RAT-07'),
                ('0192f0c4-7007-7000-8000-000000000003', 'MOTOR-GR', 'MOTOR-GR-CORE', 'BASE-WINDSCREEN', 'Windscreen is a flat 25.00', '{"vehicle":{"elementId":"veh-1","registrationNumber":"YAA1234","firstRegistrationYear":2020,"engineCapacityCc":1400,"vehicleValue":"15000.00","usage":"PRIVATE"},"driver":{"elementId":"drv-1","dateOfBirth":"1985-06-15","claimsLast5Years":0},"coverages":["WINDSCREEN"]}'::jsonb, 'WINDSCREEN', DATE '2026-11-01', 25.00, 1, now(), 'migration:BO-RAT-07'),
                ('0192f0c4-7007-7000-8000-000000000004', 'MOTOR-GR', 'MOTOR-GR-CORE', 'MINIMUM-OWN-DAMAGE', 'Own damage on a 1,000 car is lifted to the 90.00 minimum', '{"vehicle":{"elementId":"veh-1","registrationNumber":"YAA1234","firstRegistrationYear":2020,"engineCapacityCc":1400,"vehicleValue":"1000.00","usage":"PRIVATE"},"driver":{"elementId":"drv-1","dateOfBirth":"1985-06-15","claimsLast5Years":0},"coverages":["OWN-DAMAGE"]}'::jsonb, 'OWN-DAMAGE', DATE '2026-11-01', 90.00, 1, now(), 'migration:BO-RAT-07'),
                ('0192f0c4-7007-7000-8000-000000000005', 'MOTOR-GR', 'MOTOR-GR-CORE', 'CLAIMS2-OWN-DAMAGE', 'Own damage with two claims: 315.00 x 1.2500', '{"vehicle":{"elementId":"veh-1","registrationNumber":"YAA1234","firstRegistrationYear":2020,"engineCapacityCc":1400,"vehicleValue":"15000.00","usage":"PRIVATE"},"driver":{"elementId":"drv-1","dateOfBirth":"1985-06-15","claimsLast5Years":2},"coverages":["OWN-DAMAGE"]}'::jsonb, 'OWN-DAMAGE', DATE '2026-11-01', 393.75, 1, now(), 'migration:BO-RAT-07'),
                ('0192f0c4-7007-7000-8000-000000000006', 'MOTOR-GR', 'MOTOR-GR-CORE', 'CLAIMS2-MTPL', 'MTPL with two claims: 135.00 x 1.2500', '{"vehicle":{"elementId":"veh-1","registrationNumber":"YAA1234","firstRegistrationYear":2020,"engineCapacityCc":1400,"vehicleValue":"15000.00","usage":"PRIVATE"},"driver":{"elementId":"drv-1","dateOfBirth":"1985-06-15","claimsLast5Years":2},"coverages":["MTPL"]}'::jsonb, 'MTPL', DATE '2026-11-01', 168.75, 1, now(), 'migration:BO-RAT-07')
                ON CONFLICT DO NOTHING
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "golden_case",
                schema: "rat");

            migrationBuilder.DropTable(
                name: "golden_rebaseline",
                schema: "rat");

            migrationBuilder.DropTable(
                name: "golden_run",
                schema: "rat");
        }
    }
}
