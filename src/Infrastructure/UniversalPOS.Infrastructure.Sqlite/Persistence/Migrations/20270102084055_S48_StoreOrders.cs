using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S48_StoreOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "store_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    request_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    number = table.Column<int>(type: "INTEGER", nullable: false),
                    link = table.Column<string>(type: "TEXT", maxLength: 22, nullable: false),
                    phone = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    poster = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    mobile = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    lines_json = table.Column<string>(type: "TEXT", nullable: false),
                    item_count = table.Column<int>(type: "INTEGER", nullable: false),
                    total = table.Column<long>(type: "INTEGER", nullable: false),
                    pick_up_at = table.Column<string>(type: "TEXT", nullable: false),
                    answer_by = table.Column<string>(type: "TEXT", nullable: false),
                    placed_at = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<int>(type: "INTEGER", nullable: false),
                    held_until = table.Column<string>(type: "TEXT", nullable: true),
                    accepted_at = table.Column<string>(type: "TEXT", nullable: true),
                    accepted_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    closed_at = table.Column<string>(type: "TEXT", nullable: true),
                    closed_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    erased_at = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_store_orders", x => x.id);
                    table.ForeignKey(
                        name: "fk_store_orders_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_store_orders_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_store_orders_branch_id",
                table: "store_orders",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_store_orders_device_id_placed_at",
                table: "store_orders",
                columns: new[] { "device_id", "placed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_store_orders_device_id_request_id",
                table: "store_orders",
                columns: new[] { "device_id", "request_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_store_orders_device_id_status",
                table: "store_orders",
                columns: new[] { "device_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_store_orders_link",
                table: "store_orders",
                column: "link",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_store_orders_tenant_id",
                table: "store_orders",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "store_orders");
        }
    }
}
