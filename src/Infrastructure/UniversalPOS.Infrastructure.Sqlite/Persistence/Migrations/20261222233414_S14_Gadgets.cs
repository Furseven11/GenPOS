using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S14_Gadgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "serials",
                table: "stock_transfer_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "serials",
                table: "stock_transfer_entry_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "serials",
                table: "stock_document_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "replace_until",
                table: "sale_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "salesperson_id",
                table: "sale_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "salesperson_name",
                table: "sale_lines",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "serials",
                table: "sale_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "warranty_by",
                table: "sale_lines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "warranty_until",
                table: "sale_lines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "serial_tracking",
                table: "products",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "specs",
                table: "products",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "warranty_by",
                table: "products",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "warranty_months",
                table: "products",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "warranty_replace_days",
                table: "products",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "warranty_by",
                table: "categories",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "warranty_months",
                table: "categories",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "warranty_replace_days",
                table: "categories",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "installments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    lender = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    months = table.Column<int>(type: "INTEGER", nullable: false),
                    approval_code = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    customer_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    sold_at = table.Column<string>(type: "TEXT", nullable: false),
                    balance = table.Column<long>(type: "INTEGER", nullable: false),
                    fees = table.Column<long>(type: "INTEGER", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_installments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "job_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    customer_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    customer_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    product_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    item_name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    serial = table.Column<string>(type: "TEXT", maxLength: 121, nullable: true),
                    problem = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    accessories = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    sold_on = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    replace_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    warranty_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    warranty_by = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    opened_at = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    sent_to = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    is_replaced = table.Column<bool>(type: "INTEGER", nullable: false),
                    new_serial = table.Column<string>(type: "TEXT", maxLength: 121, nullable: true),
                    unit_open = table.Column<bool>(type: "INTEGER", nullable: false),
                    bill_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    bill_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    released_at = table.Column<string>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false),
                    lines_json = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_orders", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "quotations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    is_package = table.Column<bool>(type: "INTEGER", nullable: false),
                    title = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    customer_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    customer_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    valid_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    notes = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    prepared_by = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    lines_json = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quotations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reservations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    is_pre_order = table.Column<bool>(type: "INTEGER", nullable: false),
                    customer_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    customer_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    lines_json = table.Column<string>(type: "TEXT", nullable: false),
                    date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    first_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    rule = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    notes = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    balance = table.Column<long>(type: "INTEGER", nullable: false),
                    kept = table.Column<long>(type: "INTEGER", nullable: false),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "serial_units",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    product_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sku = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    product_name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    serial = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    serial2 = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    state = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    needs_check = table.Column<bool>(type: "INTEGER", nullable: false),
                    sold_twice = table.Column<bool>(type: "INTEGER", nullable: false),
                    supplier_name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    received_at = table.Column<string>(type: "TEXT", nullable: true),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    sold_at = table.Column<string>(type: "TEXT", nullable: true),
                    customer_name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    replace_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    warranty_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    warranty_by = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_serial_units", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "installment_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    fee = table.Column<long>(type: "INTEGER", nullable: false),
                    reference = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    paid_on = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    undoes = table.Column<Guid>(type: "TEXT", nullable: true),
                    note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    installment_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_installment_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_installment_entries_installments_installment_id",
                        column: x => x.installment_id,
                        principalTable: "installments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "job_order_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    party = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    new_serial = table.Column<string>(type: "TEXT", maxLength: 121, nullable: true),
                    lines_json = table.Column<string>(type: "TEXT", nullable: false),
                    job_order_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_order_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_job_order_entries_job_orders_job_order_id",
                        column: x => x.job_order_id,
                        principalTable: "job_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "reservation_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    method_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    method_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    reference = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    reservation_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_reservation_entries_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "serial_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    document_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    document_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    party = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    replace_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    warranty_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    warranty_by = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    unit_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_serial_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_serial_entries_serial_units_unit_id",
                        column: x => x.unit_id,
                        principalTable: "serial_units",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_installment_entries_installment_id",
                table: "installment_entries",
                column: "installment_id");

            migrationBuilder.CreateIndex(
                name: "ix_installments_branch_id_balance",
                table: "installments",
                columns: new[] { "branch_id", "balance" });

            migrationBuilder.CreateIndex(
                name: "ix_installments_sale_id",
                table: "installments",
                column: "sale_id");

            migrationBuilder.CreateIndex(
                name: "ix_job_order_entries_job_order_id",
                table: "job_order_entries",
                column: "job_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_job_orders_bill_id",
                table: "job_orders",
                column: "bill_id");

            migrationBuilder.CreateIndex(
                name: "ix_job_orders_branch_id_status_opened_at",
                table: "job_orders",
                columns: new[] { "branch_id", "status", "opened_at" });

            migrationBuilder.CreateIndex(
                name: "ix_quotations_sale_id",
                table: "quotations",
                column: "sale_id");

            migrationBuilder.CreateIndex(
                name: "ix_quotations_tenant_id_is_package_status_updated_at",
                table: "quotations",
                columns: new[] { "tenant_id", "is_package", "status", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_entries_reservation_id",
                table: "reservation_entries",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_branch_id_status_created_at",
                table: "reservations",
                columns: new[] { "branch_id", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_sale_id",
                table: "reservations",
                column: "sale_id");

            migrationBuilder.CreateIndex(
                name: "ix_serial_entries_unit_id",
                table: "serial_entries",
                column: "unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_serial_units_branch_id_serial",
                table: "serial_units",
                columns: new[] { "branch_id", "serial" });

            migrationBuilder.CreateIndex(
                name: "ix_serial_units_branch_id_serial2",
                table: "serial_units",
                columns: new[] { "branch_id", "serial2" },
                filter: "serial2 IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_serial_units_branch_id_state_product_id",
                table: "serial_units",
                columns: new[] { "branch_id", "state", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_serial_units_sale_id",
                table: "serial_units",
                column: "sale_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "installment_entries");

            migrationBuilder.DropTable(
                name: "job_order_entries");

            migrationBuilder.DropTable(
                name: "quotations");

            migrationBuilder.DropTable(
                name: "reservation_entries");

            migrationBuilder.DropTable(
                name: "serial_entries");

            migrationBuilder.DropTable(
                name: "installments");

            migrationBuilder.DropTable(
                name: "job_orders");

            migrationBuilder.DropTable(
                name: "reservations");

            migrationBuilder.DropTable(
                name: "serial_units");

            migrationBuilder.DropColumn(
                name: "serials",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "serials",
                table: "stock_transfer_entry_lines");

            migrationBuilder.DropColumn(
                name: "serials",
                table: "stock_document_lines");

            migrationBuilder.DropColumn(
                name: "replace_until",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "salesperson_id",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "salesperson_name",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "serials",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "warranty_by",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "warranty_until",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "serial_tracking",
                table: "products");

            migrationBuilder.DropColumn(
                name: "specs",
                table: "products");

            migrationBuilder.DropColumn(
                name: "warranty_by",
                table: "products");

            migrationBuilder.DropColumn(
                name: "warranty_months",
                table: "products");

            migrationBuilder.DropColumn(
                name: "warranty_replace_days",
                table: "products");

            migrationBuilder.DropColumn(
                name: "warranty_by",
                table: "categories");

            migrationBuilder.DropColumn(
                name: "warranty_months",
                table: "categories");

            migrationBuilder.DropColumn(
                name: "warranty_replace_days",
                table: "categories");
        }
    }
}
