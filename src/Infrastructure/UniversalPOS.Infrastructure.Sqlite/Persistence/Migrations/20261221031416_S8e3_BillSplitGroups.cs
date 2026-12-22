using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S8e3_BillSplitGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "special_diners",
                table: "sales",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "special_split",
                table: "sales",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<long>(
                name: "special_share",
                table: "sale_lines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10000L); // 1.0 (scaled ×10,000): existing lines got the whole discount

            migrationBuilder.CreateTable(
                name: "sale_beneficiaries",
                columns: table => new
                {
                    position = table.Column<int>(type: "INTEGER", nullable: false),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    beneficiary_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    gross = table.Column<long>(type: "INTEGER", nullable: false),
                    special_discount = table.Column<long>(type: "INTEGER", nullable: false),
                    vat_exemption = table.Column<long>(type: "INTEGER", nullable: false),
                    net = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_beneficiaries", x => new { x.sale_id, x.position });
                    table.ForeignKey(
                        name: "fk_sale_beneficiaries_discount_beneficiaries_beneficiary_id",
                        column: x => x.beneficiary_id,
                        principalTable: "discount_beneficiaries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sale_beneficiaries_sales_sale_id",
                        column: x => x.sale_id,
                        principalTable: "sales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sale_beneficiaries_beneficiary_id",
                table: "sale_beneficiaries",
                column: "beneficiary_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sale_beneficiaries");

            migrationBuilder.DropColumn(
                name: "special_diners",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "special_split",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "special_share",
                table: "sale_lines");
        }
    }
}
