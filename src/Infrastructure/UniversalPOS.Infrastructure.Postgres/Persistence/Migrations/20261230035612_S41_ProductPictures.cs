using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S41_ProductPictures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "picture_holders",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_picture_holders", x => new { x.tenant_id, x.product_id, x.device_id });
                });

            // Which counters have which picture (docs/SPRINT-41.md); never the pictures. Each business sees only its own.
            migrationBuilder.Sql("""
                ALTER TABLE sync.picture_holders ENABLE ROW LEVEL SECURITY;
                ALTER TABLE sync.picture_holders FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON sync.picture_holders USING (tenant_id = platform.current_tenant());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "picture_holders",
                schema: "sync");
        }
    }
}
