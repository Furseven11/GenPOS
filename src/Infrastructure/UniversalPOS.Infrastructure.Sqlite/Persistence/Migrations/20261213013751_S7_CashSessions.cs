using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S7_CashSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "sequence",
                table: "terminal_totals",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            // Number the entries written before Sprint 07 in the order they happened, per terminal, so the first Z-reading
            // after the upgrade covers them all (sequence 1..n).
            migrationBuilder.Sql(
                "UPDATE terminal_totals SET sequence = (SELECT r.rn FROM (SELECT id, ROW_NUMBER() OVER (PARTITION BY device_id " +
                "ORDER BY occurred_at, id) AS rn FROM terminal_totals) r WHERE r.id = terminal_totals.id);");

            migrationBuilder.CreateTable(
                name: "cash_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    number = table.Column<long>(type: "INTEGER", nullable: false),
                    opened_by = table.Column<Guid>(type: "TEXT", nullable: false),
                    opened_at = table.Column<string>(type: "TEXT", nullable: false),
                    starting_fund = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    closed_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    closed_at = table.Column<string>(type: "TEXT", nullable: true),
                    expected_cash = table.Column<long>(type: "INTEGER", nullable: false),
                    counted_cash = table.Column<long>(type: "INTEGER", nullable: false),
                    over_short = table.Column<long>(type: "INTEGER", nullable: false),
                    over_short_reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    z_reading_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cash_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_cash_sessions_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_sessions_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "readings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 2, nullable: false),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    z_counter = table.Column<long>(type: "INTEGER", nullable: true),
                    session_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    business_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    period_from = table.Column<string>(type: "TEXT", nullable: false),
                    period_to = table.Column<string>(type: "TEXT", nullable: false),
                    from_sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    to_sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    previous_grand_total = table.Column<long>(type: "INTEGER", nullable: false),
                    present_grand_total = table.Column<long>(type: "INTEGER", nullable: false),
                    gross_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    net_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    totals_json = table.Column<string>(type: "TEXT", nullable: false),
                    text = table.Column<string>(type: "TEXT", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: false),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_readings", x => x.id);
                    table.ForeignKey(
                        name: "fk_readings_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_readings_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cash_count_lines",
                columns: table => new
                {
                    denomination = table.Column<decimal>(type: "TEXT", nullable: false),
                    session_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cash_count_lines", x => new { x.session_id, x.denomination });
                    table.ForeignKey(
                        name: "fk_cash_count_lines_cash_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "cash_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "cash_movements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    session_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    document_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    document_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    method_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    method_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    is_cash = table.Column<bool>(type: "INTEGER", nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    reason = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    note = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cash_movements", x => x.id);
                    table.ForeignKey(
                        name: "fk_cash_movements_cash_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "cash_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_movements_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_terminal_totals_device_id_sequence",
                table: "terminal_totals",
                columns: new[] { "device_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ix_cash_movements_kind_document_id",
                table: "cash_movements",
                columns: new[] { "kind", "document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_cash_movements_session_id",
                table: "cash_movements",
                column: "session_id");

            migrationBuilder.CreateIndex(
                name: "ix_cash_movements_tenant_id",
                table: "cash_movements",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_cash_sessions_branch_id",
                table: "cash_sessions",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_cash_sessions_device_id_number",
                table: "cash_sessions",
                columns: new[] { "device_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cash_sessions_device_id_status",
                table: "cash_sessions",
                columns: new[] { "device_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_cash_sessions_one_open_per_device",
                table: "cash_sessions",
                column: "device_id",
                unique: true,
                filter: "status = 'Open'");

            migrationBuilder.CreateIndex(
                name: "ix_cash_sessions_tenant_id",
                table: "cash_sessions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_readings_branch_id",
                table: "readings",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_readings_device_id_created_at",
                table: "readings",
                columns: new[] { "device_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_readings_device_id_type_number",
                table: "readings",
                columns: new[] { "device_id", "type", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_readings_device_id_z_counter",
                table: "readings",
                columns: new[] { "device_id", "z_counter" },
                unique: true,
                filter: "z_counter IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_readings_session_id",
                table: "readings",
                column: "session_id");

            migrationBuilder.CreateIndex(
                name: "ix_readings_tenant_id",
                table: "readings",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cash_count_lines");

            migrationBuilder.DropTable(
                name: "cash_movements");

            migrationBuilder.DropTable(
                name: "readings");

            migrationBuilder.DropTable(
                name: "cash_sessions");

            migrationBuilder.DropIndex(
                name: "ix_terminal_totals_device_id_sequence",
                table: "terminal_totals");

            migrationBuilder.DropColumn(
                name: "sequence",
                table: "terminal_totals");
        }
    }
}
