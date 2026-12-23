using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Provider.Migrations
{
    /// <inheritdoc />
    public partial class S17_ProviderAdminPage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(ProviderAdminFunctions.Create);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(ProviderAdminFunctions.Drop);
    }
}
