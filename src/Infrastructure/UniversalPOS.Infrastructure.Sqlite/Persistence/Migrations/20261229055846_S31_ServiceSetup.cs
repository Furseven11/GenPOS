using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S31_ServiceSetup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The e-wallet setup is shared from this version on (docs/SPRINT-31.md). An older version skipped it when it came down, so the list is
            // read once more from the start; what is here already is left alone.
            migrationBuilder.Sql("DELETE FROM app_settings WHERE key = 'sync.pull_cursor';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to take back: only the reading position changed.
        }
    }
}
