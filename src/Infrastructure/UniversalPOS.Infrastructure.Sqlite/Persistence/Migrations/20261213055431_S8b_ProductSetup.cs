using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S8b_ProductSetup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "discount_recipient_id_encrypted",
                table: "sales",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "discount_recipient_id_last4",
                table: "sales",
                type: "TEXT",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "discount_recipient_name",
                table: "sales",
                type: "TEXT",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "discount_recipient_id_encrypted",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "discount_recipient_id_last4",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "discount_recipient_name",
                table: "sales");
        }
    }
}
