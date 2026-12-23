using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S15_BusinessReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "order_code",
                schema: "reporting",
                table: "sales",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sale_lines",
                schema: "reporting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sku = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    net = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    vat = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    cost = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_lines", x => new { x.tenant_id, x.sale_id, x.line_number });
                });

            migrationBuilder.CreateTable(
                name: "sale_return_lines",
                schema: "reporting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sku = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    net = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    vat = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    cost = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_return_lines", x => new { x.tenant_id, x.return_id, x.line_number });
                });

            // A business sees its own rows only. Sales and returns are filed again from the inbox to fill their lines and order codes;
            // filing is insert-if-missing, so amounts, voids and stock stay as they are.
            migrationBuilder.Sql("""
                ALTER TABLE reporting.sale_lines ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.sale_lines FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.sale_lines USING (tenant_id = platform.current_tenant());
                ALTER TABLE reporting.sale_return_lines ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.sale_return_lines FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.sale_return_lines USING (tenant_id = platform.current_tenant());
                UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL
                WHERE processing_status = 'processed' AND event_type IN ('sales.sale.completed', 'sales.return.completed');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sale_lines",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "sale_return_lines",
                schema: "reporting");

            migrationBuilder.DropColumn(
                name: "order_code",
                schema: "reporting",
                table: "sales");
        }
    }
}
