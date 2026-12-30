using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S44_SoldAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "sold_at",
                table: "products",
                type: "TEXT",
                nullable: true);

            // An older version read the products without their branches, so the list is read once more; what is here only gets those.
            migrationBuilder.Sql("DELETE FROM app_settings WHERE key = 'sync.pull_cursor';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "sold_at",
                table: "products");
        }
    }
}
