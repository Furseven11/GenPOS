using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S32_DeliveryDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "line_remarks",
                schema: "reporting",
                table: "portal_stock_documents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "delivery_drafts",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    items = table.Column<int>(type: "integer", nullable: false),
                    content = table.Column<string>(type: "jsonb", nullable: false),
                    kept_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kept_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_drafts", x => new { x.tenant_id, x.id });
                });

            // Unfinished deliveries (docs/SPRINT-32.md). Each business sees only its own, as in every table of clients.
            migrationBuilder.Sql("""
                ALTER TABLE reporting.delivery_drafts ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.delivery_drafts FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.delivery_drafts USING (tenant_id = platform.current_tenant());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "delivery_drafts",
                schema: "reporting");

            migrationBuilder.DropColumn(
                name: "line_remarks",
                schema: "reporting",
                table: "portal_stock_documents");
        }
    }
}
