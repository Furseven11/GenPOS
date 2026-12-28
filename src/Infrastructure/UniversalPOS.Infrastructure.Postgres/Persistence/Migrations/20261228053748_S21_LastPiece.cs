using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S21_LastPiece : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_holds",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_holds", x => new { x.tenant_id, x.branch_id, x.device_id, x.product_id, x.movement_id });
                });

            migrationBuilder.CreateTable(
                name: "stock_rules",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_piece_on = table.Column<bool>(type: "boolean", nullable: false),
                    almost_out = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    offline_needs_manager = table.Column<bool>(type: "boolean", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_by_device = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_rules", x => new { x.tenant_id, x.branch_id });
                });

            // Last-piece check (docs/SPRINT-21.md). Each business sees only its own rows, as in every table of clients.
            migrationBuilder.Sql("""
                ALTER TABLE sync.stock_holds ENABLE ROW LEVEL SECURITY;
                ALTER TABLE sync.stock_holds FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON sync.stock_holds USING (tenant_id = platform.current_tenant());
                ALTER TABLE sync.stock_rules ENABLE ROW LEVEL SECURITY;
                ALTER TABLE sync.stock_rules FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON sync.stock_rules USING (tenant_id = platform.current_tenant());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_holds",
                schema: "sync");

            migrationBuilder.DropTable(
                name: "stock_rules",
                schema: "sync");
        }
    }
}
