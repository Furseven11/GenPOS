using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S23_PortalStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "portal_stock_documents",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    supplier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    reference = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    notes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    posted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    reversal_of_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_portal_stock_documents", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_portal_stock_documents_reversal_of_id",
                schema: "reporting",
                table: "portal_stock_documents",
                column: "reversal_of_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_portal_stock_documents_tenant_id_branch_id_number",
                schema: "reporting",
                table: "portal_stock_documents",
                columns: new[] { "tenant_id", "branch_id", "number" },
                unique: true);

            // Stock changed on the portal (docs/SPRINT-23.md). Each business sees only its own rows, as in every table of clients.
            migrationBuilder.Sql("""
                ALTER TABLE reporting.portal_stock_documents ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.portal_stock_documents FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.portal_stock_documents USING (tenant_id = platform.current_tenant());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "portal_stock_documents",
                schema: "reporting");
        }
    }
}
