using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S13_StockTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_transfers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    from_branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    from_device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    to_branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    from_store_name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    to_store_name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    problem = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    notes = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    sent_at = table.Column<string>(type: "TEXT", nullable: true),
                    sent_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    sent_by_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_transfers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "stock_transfer_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    more_coming = table.Column<bool>(type: "INTEGER", nullable: false),
                    reversal_of_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    transfer_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_transfer_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_stock_transfer_entries_stock_transfers_transfer_id",
                        column: x => x.transfer_id,
                        principalTable: "stock_transfers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stock_transfer_lines",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    product_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sku = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    product_name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    unit_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    unit_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    unit_size = table.Column<long>(type: "INTEGER", nullable: false),
                    base_unit_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    quantity_in_base = table.Column<long>(type: "INTEGER", nullable: false),
                    unit_cost = table.Column<long>(type: "INTEGER", nullable: false),
                    received = table.Column<long>(type: "INTEGER", nullable: false),
                    put_back = table.Column<long>(type: "INTEGER", nullable: false),
                    lost = table.Column<long>(type: "INTEGER", nullable: false),
                    transfer_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_transfer_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_stock_transfer_lines_stock_transfers_transfer_id",
                        column: x => x.transfer_id,
                        principalTable: "stock_transfers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stock_transfer_entry_lines",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    quantity_in_base = table.Column<long>(type: "INTEGER", nullable: false),
                    entry_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_transfer_entry_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_stock_transfer_entry_lines_stock_transfer_entries_entry_id",
                        column: x => x.entry_id,
                        principalTable: "stock_transfer_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfer_entries_transfer_id",
                table: "stock_transfer_entries",
                column: "transfer_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfer_entry_lines_entry_id",
                table: "stock_transfer_entry_lines",
                column: "entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfer_lines_transfer_id_line_number",
                table: "stock_transfer_lines",
                columns: new[] { "transfer_id", "line_number" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_from_branch_id_status",
                table: "stock_transfers",
                columns: new[] { "from_branch_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_to_branch_id_status",
                table: "stock_transfers",
                columns: new[] { "to_branch_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_transfer_entry_lines");

            migrationBuilder.DropTable(
                name: "stock_transfer_lines");

            migrationBuilder.DropTable(
                name: "stock_transfer_entries");

            migrationBuilder.DropTable(
                name: "stock_transfers");
        }
    }
}
