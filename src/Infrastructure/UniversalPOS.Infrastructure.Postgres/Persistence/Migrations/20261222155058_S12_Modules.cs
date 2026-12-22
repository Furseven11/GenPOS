using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S12_Modules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "account_modules",
                schema: "platform",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    included = table.Column<bool>(type: "boolean", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_account_modules", x => new { x.account_id, x.module });
                    table.ForeignKey(
                        name: "fk_account_modules_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "platform",
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "store_modules",
                schema: "platform",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_store_modules", x => new { x.tenant_id, x.branch_id, x.module });
                    table.ForeignKey(
                        name: "fk_store_modules_branches_branch_id",
                        column: x => x.branch_id,
                        principalSchema: "organization",
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_store_modules_branch_id",
                schema: "platform",
                table: "store_modules",
                column: "branch_id");

            // What an account has is seen by that account only (the accounts policy decides); a store's switches by its business.
            migrationBuilder.Sql("""
                ALTER TABLE platform.account_modules ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.account_modules FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON platform.account_modules USING (account_id IN (SELECT id FROM platform.accounts));
                ALTER TABLE platform.store_modules ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.store_modules FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON platform.store_modules USING (tenant_id = platform.current_tenant());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "account_modules",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "store_modules",
                schema: "platform");
        }
    }
}
