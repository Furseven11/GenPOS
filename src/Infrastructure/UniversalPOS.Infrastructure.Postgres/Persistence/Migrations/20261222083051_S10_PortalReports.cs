using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S10_PortalReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "channel_commission",
                schema: "reporting",
                table: "sales",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "channel_name",
                schema: "reporting",
                table: "sales",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "cost_total",
                schema: "reporting",
                table: "sales",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "customer_id",
                schema: "reporting",
                table: "sales",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "guest_count",
                schema: "reporting",
                table: "sales",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "special_discounts",
                schema: "reporting",
                table: "sales",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "vat_exempt_sales",
                schema: "reporting",
                table: "sales",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "vat_exemptions",
                schema: "reporting",
                table: "sales",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "vatable_sales",
                schema: "reporting",
                table: "sales",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "zero_rated_sales",
                schema: "reporting",
                table: "sales",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "categories",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_categories", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "customer_ledger",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reference_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_ledger", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "customers",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    credit_limit = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    terms_days = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "expenses",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    spent_on = table.Column<DateOnly>(type: "date", nullable: false),
                    category_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    paid_from = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_expenses", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "products",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sku = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_products", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sale_payments",
                schema: "reporting",
                columns: table => new
                {
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    method_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    method_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_payments", x => new { x.sale_id, x.line_number });
                });

            migrationBuilder.CreateTable(
                name: "sale_returns",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    series_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    vat = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    cost_total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_returns", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "services",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    provider_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    fee = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    commission = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_services", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "stock_levels",
                schema: "reporting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reorder_level = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_levels", x => new { x.tenant_id, x.branch_id, x.product_id });
                });

            migrationBuilder.CreateTable(
                name: "stock_movements",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    quantity_delta = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_movements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_ledger",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reference_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_ledger", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "suppliers",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    terms_days = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_suppliers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "units",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_units", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "z_readings",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    z_counter = table.Column<long>(type: "bigint", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    previous_grand_total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    present_grand_total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    net = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_z_readings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_categories_tenant_id",
                schema: "reporting",
                table: "categories",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_ledger_tenant_id_customer_id_occurred_at",
                schema: "reporting",
                table: "customer_ledger",
                columns: new[] { "tenant_id", "customer_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_customers_tenant_id",
                schema: "reporting",
                table: "customers",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_expenses_tenant_id_branch_id_occurred_at",
                schema: "reporting",
                table: "expenses",
                columns: new[] { "tenant_id", "branch_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_products_tenant_id_sku",
                schema: "reporting",
                table: "products",
                columns: new[] { "tenant_id", "sku" });

            migrationBuilder.CreateIndex(
                name: "ix_sale_payments_tenant_id_branch_id_occurred_at",
                schema: "reporting",
                table: "sale_payments",
                columns: new[] { "tenant_id", "branch_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_tenant_id_branch_id_occurred_at",
                schema: "reporting",
                table: "sale_returns",
                columns: new[] { "tenant_id", "branch_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_services_tenant_id_branch_id_occurred_at",
                schema: "reporting",
                table: "services",
                columns: new[] { "tenant_id", "branch_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_id_branch_id_product_id",
                schema: "reporting",
                table: "stock_movements",
                columns: new[] { "tenant_id", "branch_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_ledger_tenant_id_supplier_id_occurred_at",
                schema: "reporting",
                table: "supplier_ledger",
                columns: new[] { "tenant_id", "supplier_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_tenant_id",
                schema: "reporting",
                table: "suppliers",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_units_tenant_id",
                schema: "reporting",
                table: "units",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_z_readings_device_id_z_counter",
                schema: "reporting",
                table: "z_readings",
                columns: new[] { "device_id", "z_counter" });

            migrationBuilder.CreateIndex(
                name: "ix_z_readings_tenant_id_branch_id_business_date",
                schema: "reporting",
                table: "z_readings",
                columns: new[] { "tenant_id", "branch_id", "business_date" });
        
            // Records the devices already uploaded were kept in the inbox as processed; file them into the new tables.
            // Every write is idempotent (insert-if-missing, highest version wins), so processing them again is safe.
            migrationBuilder.Sql("""
                UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL
                WHERE processing_status = 'processed' AND event_type IN (
                    'sales.sale.completed', 'sales.return.completed', 'sales.sale.voided', 'inventory.document.posted',
                    'inventory.reorder_level.set', 'catalog.product.created', 'catalog.product.updated', 'catalog.unit.upserted',
                    'catalog.category.upserted', 'customers.customer.saved', 'customers.transaction.posted', 'supplier.saved',
                    'supplier_transaction.posted', 'service.recorded', 'service.voided', 'expense.recorded', 'expense.voided',
                    'readings.z.taken');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "categories",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "customer_ledger",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "customers",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "expenses",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "products",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "sale_payments",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "sale_returns",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "services",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "stock_levels",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "stock_movements",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "supplier_ledger",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "suppliers",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "units",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "z_readings",
                schema: "reporting");

            migrationBuilder.DropColumn(
                name: "channel_commission",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "channel_name",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "cost_total",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "customer_id",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "guest_count",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "special_discounts",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "vat_exempt_sales",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "vat_exemptions",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "vatable_sales",
                schema: "reporting",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "zero_rated_sales",
                schema: "reporting",
                table: "sales");
        }
    }
}
