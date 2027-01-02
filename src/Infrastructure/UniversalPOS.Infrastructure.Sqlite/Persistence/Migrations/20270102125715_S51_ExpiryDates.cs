using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S51_ExpiryDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "expires_on",
                table: "stock_document_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "stock_expiries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    product_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    area = table.Column<int>(type: "INTEGER", nullable: false),
                    expires_on = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    movement_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    document_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    closed_at = table.Column<string>(type: "TEXT", nullable: true),
                    used_up = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_expiries", x => x.id);
                    table.ForeignKey(
                        name: "fk_stock_expiries_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_expiries_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_expiries_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_branch_id_expires_on",
                table: "stock_expiries",
                columns: new[] { "branch_id", "expires_on" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_branch_id_product_id",
                table: "stock_expiries",
                columns: new[] { "branch_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_document_id",
                table: "stock_expiries",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_product_id",
                table: "stock_expiries",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_tenant_id",
                table: "stock_expiries",
                column: "tenant_id");

            // An older version skipped the expiration dates in the stock list, so it is read once more; what is here is left alone.
            migrationBuilder.Sql("DELETE FROM sync_cursors WHERE stream = 'stock';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_expiries");

            migrationBuilder.DropColumn(
                name: "expires_on",
                table: "stock_document_lines");
        }
    }
}
