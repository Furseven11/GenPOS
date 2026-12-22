using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Portal.Migrations
{
    /// <inheritdoc />
    public partial class S11_PortalSignUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "tenant_id",
                schema: "portal",
                table: "AspNetUsers",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "account_id",
                schema: "portal",
                table: "AspNetUsers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "must_choose_password",
                schema: "portal",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "terms_accepted_at",
                schema: "portal",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_version",
                schema: "portal",
                table: "AspNetUsers",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sign_up_mails",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sign_up_mails", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sign_ups",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    password_hash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    code_hash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    code_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    wrong_codes = table.Column<int>(type: "integer", nullable: false),
                    terms_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sign_ups", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_users_account_id",
                schema: "portal",
                table: "AspNetUsers",
                column: "account_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sign_up_mails_email_at",
                schema: "portal",
                table: "sign_up_mails",
                columns: new[] { "email", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_sign_ups_created_at",
                schema: "portal",
                table: "sign_ups",
                column: "created_at");

            // Only the sign-in store may read who is signing up, never a business query.
            foreach (var table in new[] { "sign_ups", "sign_up_mails" })
            {
                migrationBuilder.Sql($"""
                    ALTER TABLE portal.{table} ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE portal.{table} FORCE ROW LEVEL SECURITY;
                    CREATE POLICY sign_in_store ON portal.{table} USING (current_setting('tm.identity', true) = 'on');
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sign_up_mails",
                schema: "portal");

            migrationBuilder.DropTable(
                name: "sign_ups",
                schema: "portal");

            migrationBuilder.DropIndex(
                name: "ix_asp_net_users_account_id",
                schema: "portal",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "account_id",
                schema: "portal",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "must_choose_password",
                schema: "portal",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "terms_accepted_at",
                schema: "portal",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "terms_version",
                schema: "portal",
                table: "AspNetUsers");

            migrationBuilder.AlterColumn<Guid>(
                name: "tenant_id",
                schema: "portal",
                table: "AspNetUsers",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
