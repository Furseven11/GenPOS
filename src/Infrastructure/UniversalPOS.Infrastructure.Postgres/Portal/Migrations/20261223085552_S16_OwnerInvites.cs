using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Portal.Migrations
{
    /// <inheritdoc />
    public partial class S16_OwnerInvites : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "owner_invites",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    display_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    by_email = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_owner_invites", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_owner_invites_account_id",
                schema: "portal",
                table: "owner_invites",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_owner_invites_code_hash",
                schema: "portal",
                table: "owner_invites",
                column: "code_hash",
                unique: true);

            // Read before anyone is signed in, like sign_ups: only the sign-in store sees it.
            migrationBuilder.Sql("""
                ALTER TABLE portal.owner_invites ENABLE ROW LEVEL SECURITY;
                ALTER TABLE portal.owner_invites FORCE ROW LEVEL SECURITY;
                CREATE POLICY sign_in_store ON portal.owner_invites USING (current_setting('tm.identity', true) = 'on');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "owner_invites",
                schema: "portal");
        }
    }
}
