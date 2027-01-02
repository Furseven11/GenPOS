using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S50_Bundles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "bundle_size",
                table: "sale_lines",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "bundle_total",
                table: "product_price_breaks",
                type: "INTEGER",
                nullable: true);

            // An older version read a quantity price without its bundle price, so the list is read once more; what is here only gets that.
            migrationBuilder.Sql("DELETE FROM app_settings WHERE key = 'sync.pull_cursor';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "bundle_size",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "bundle_total",
                table: "product_price_breaks");
        }
    }
}
