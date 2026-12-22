using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S8e4_DeliveryFoodReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_kitchen_tickets_branch_id",
                table: "kitchen_tickets");

            migrationBuilder.AddColumn<long>(
                name: "channel_commission",
                table: "sales",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "channel_commission_percent",
                table: "sales",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "channel_id",
                table: "sales",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "channel_name",
                table: "sales",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "channel_order_id",
                table: "sales",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "guest_count",
                table: "sales",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "server_user_id",
                table: "sales",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "menu_availability_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    product_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    available = table.Column<bool>(type: "INTEGER", nullable: false),
                    changed_at = table.Column<string>(type: "TEXT", nullable: false),
                    changed_by = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_menu_availability_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_menu_availability_changes_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_menu_availability_changes_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_menu_availability_changes_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_kitchen_tickets_branch_id_created_at",
                table: "kitchen_tickets",
                columns: new[] { "branch_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_menu_availability_changes_branch_id_changed_at",
                table: "menu_availability_changes",
                columns: new[] { "branch_id", "changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_menu_availability_changes_product_id",
                table: "menu_availability_changes",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_menu_availability_changes_tenant_id",
                table: "menu_availability_changes",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "menu_availability_changes");

            migrationBuilder.DropIndex(
                name: "ix_kitchen_tickets_branch_id_created_at",
                table: "kitchen_tickets");

            migrationBuilder.DropColumn(
                name: "channel_commission",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "channel_commission_percent",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "channel_id",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "channel_name",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "channel_order_id",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "guest_count",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "server_user_id",
                table: "sales");

            migrationBuilder.CreateIndex(
                name: "ix_kitchen_tickets_branch_id",
                table: "kitchen_tickets",
                column: "branch_id");
        }
    }
}
