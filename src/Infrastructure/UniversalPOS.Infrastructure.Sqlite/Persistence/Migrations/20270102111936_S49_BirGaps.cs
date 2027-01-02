using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S49_BirGaps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cancelled_reference",
                table: "terminal_registrations",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "percentage_tax",
                table: "terminal_registrations",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "child_birth_date_encrypted",
                table: "discount_beneficiaries",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "child_name_encrypted",
                table: "discount_beneficiaries",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "manual_invoices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    original_number = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    manual_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    manual_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    vat_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_manual_invoices", x => x.id);
                    table.ForeignKey(
                        name: "fk_manual_invoices_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_manual_invoices_sales_sale_id",
                        column: x => x.sale_id,
                        principalTable: "sales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_manual_invoices_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_manual_invoices_branch_id",
                table: "manual_invoices",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_manual_invoices_device_id_occurred_at",
                table: "manual_invoices",
                columns: new[] { "device_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_manual_invoices_sale_id",
                table: "manual_invoices",
                column: "sale_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_manual_invoices_tenant_id_manual_number",
                table: "manual_invoices",
                columns: new[] { "tenant_id", "manual_number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "manual_invoices");

            migrationBuilder.DropColumn(
                name: "cancelled_reference",
                table: "terminal_registrations");

            migrationBuilder.DropColumn(
                name: "percentage_tax",
                table: "terminal_registrations");

            migrationBuilder.DropColumn(
                name: "child_birth_date_encrypted",
                table: "discount_beneficiaries");

            migrationBuilder.DropColumn(
                name: "child_name_encrypted",
                table: "discount_beneficiaries");
        }
    }
}
