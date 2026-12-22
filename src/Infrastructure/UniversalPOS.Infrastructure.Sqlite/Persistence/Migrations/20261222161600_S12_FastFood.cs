using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S12_FastFood : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_open_orders_branch_id",
                table: "open_orders");

            migrationBuilder.AddColumn<string>(
                name: "order_code",
                table: "sales",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "meal_name",
                table: "sale_lines",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "claimed_at",
                table: "open_orders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "kitchen_status",
                table: "open_orders",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "late_minutes",
                table: "open_orders",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "order_code",
                table: "open_orders",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ready_at",
                table: "open_orders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "recipes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    product_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    unit_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    lines_json = table.Column<string>(type: "TEXT", nullable: false),
                    updated_by = table.Column<Guid>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_recipes", x => x.id);
                    table.ForeignKey(
                        name: "fk_recipes_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_recipes_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_recipes_units_unit_id",
                        column: x => x.unit_id,
                        principalTable: "units",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_open_orders_branch_id_opened_at",
                table: "open_orders",
                columns: new[] { "branch_id", "opened_at" },
                filter: "order_code IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_recipes_product_id_unit_id",
                table: "recipes",
                columns: new[] { "product_id", "unit_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_recipes_tenant_id",
                table: "recipes",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_recipes_unit_id",
                table: "recipes",
                column: "unit_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "recipes");

            migrationBuilder.DropIndex(
                name: "ix_open_orders_branch_id_opened_at",
                table: "open_orders");

            migrationBuilder.DropColumn(
                name: "order_code",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "meal_name",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "claimed_at",
                table: "open_orders");

            migrationBuilder.DropColumn(
                name: "kitchen_status",
                table: "open_orders");

            migrationBuilder.DropColumn(
                name: "late_minutes",
                table: "open_orders");

            migrationBuilder.DropColumn(
                name: "order_code",
                table: "open_orders");

            migrationBuilder.DropColumn(
                name: "ready_at",
                table: "open_orders");

            migrationBuilder.CreateIndex(
                name: "ix_open_orders_branch_id",
                table: "open_orders",
                column: "branch_id");
        }
    }
}
