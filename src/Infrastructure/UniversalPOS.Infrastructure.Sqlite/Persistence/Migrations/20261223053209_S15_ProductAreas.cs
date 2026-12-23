using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S15_ProductAreas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "areas",
                table: "products",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            // Where each product belongs until the owner changes it (docs/SPRINT-15.md): menu items to the food businesses, items with
            // serial numbers to computers and gadgets, the rest to the store. Ingredients of a recipe are also listed with the food.
            migrationBuilder.Sql("UPDATE products SET areas = 6 WHERE type = 'Menu';");
            migrationBuilder.Sql("UPDATE products SET areas = 8 WHERE type = 'Stock' AND serial_tracking <> 0;");
            migrationBuilder.Sql("UPDATE products SET areas = areas | 6 WHERE type <> 'Menu' AND EXISTS "
                + "(SELECT 1 FROM recipes r WHERE instr(r.lines_json, lower(products.id)) > 0);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "areas",
                table: "products");
        }
    }
}
