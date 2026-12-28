using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S20_SharedStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "payload",
                table: "sync_inbox",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reason",
                table: "sync_inbox",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            // Quantity prices are shared from this version on (docs/SPRINT-20.md). An older version skipped the ones that came down, so the
            // list is read once more from the start; what is here already is left alone.
            migrationBuilder.Sql("DELETE FROM app_settings WHERE key = 'sync.pull_cursor';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "payload",
                table: "sync_inbox");

            migrationBuilder.DropColumn(
                name: "reason",
                table: "sync_inbox");
        }
    }
}
