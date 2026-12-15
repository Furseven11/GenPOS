using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S6_BirControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "beneficiary_id",
                table: "sales",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "beneficiary_name",
                table: "sales",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address",
                table: "sales",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_name",
                table: "sales",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_tin_encrypted",
                table: "sales",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_number",
                table: "sales",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "special_discount_type",
                table: "sales",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "special_discounts",
                table: "sales",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "vat_exemptions",
                table: "sales",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "series_number",
                table: "sale_voids",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "returnable",
                table: "sale_lines",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<long>(
                name: "special_discount",
                table: "sale_lines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "special_kind",
                table: "sale_lines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "vat_exemption",
                table: "sale_lines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<bool>(
                name: "bnpc",
                table: "products",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "returnable",
                table: "products",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "sc_pwd_qualified",
                table: "products",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "discount_beneficiaries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    id_number_encrypted = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    id_lookup = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    id_last4 = table.Column<string>(type: "TEXT", maxLength: 4, nullable: false),
                    tin_encrypted = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    customer_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_discount_beneficiaries", x => x.id);
                    table.ForeignKey(
                        name: "fk_discount_beneficiaries_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_discount_beneficiaries_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "document_series",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    last_number = table.Column<long>(type: "INTEGER", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_series", x => x.id);
                    table.ForeignKey(
                        name: "fk_document_series_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ejournal_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    document_type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    document_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    document_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    text = table.Column<string>(type: "TEXT", nullable: false),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    prev_hash = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 64, nullable: false),
                    hash = table.Column<string>(type: "TEXT", fixedLength: true, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ejournal_entries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sale_returns",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    series_number = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    sale_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sale_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    original_invoice_number = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    customer_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    refund_method_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    refund_method_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    total = table.Column<long>(type: "INTEGER", nullable: false),
                    vat_amount = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_returns", x => x.id);
                    table.ForeignKey(
                        name: "fk_sale_returns_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sale_returns_sales_sale_id",
                        column: x => x.sale_id,
                        principalTable: "sales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sale_returns_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "terminal_registrations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    cleared = table.Column<bool>(type: "INTEGER", nullable: false),
                    seller_name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    seller_address = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    vat_registered = table.Column<bool>(type: "INTEGER", nullable: false),
                    tin = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    business_style = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    supplier_name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    supplier_address = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    supplier_tin = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    accreditation_number = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    accreditation_valid_from = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    accreditation_valid_until = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ptu_number = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    ptu_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    min = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    serial_number = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    footer_text = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    effective_from = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    created_by = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terminal_registrations", x => x.id);
                    table.ForeignKey(
                        name: "fk_terminal_registrations_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_terminal_registrations_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "terminal_total_balances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    grand_total = table.Column<long>(type: "INTEGER", nullable: false),
                    gross_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    regular_discounts = table.Column<long>(type: "INTEGER", nullable: false),
                    special_discounts = table.Column<long>(type: "INTEGER", nullable: false),
                    vat_exemptions = table.Column<long>(type: "INTEGER", nullable: false),
                    vatable_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    vat = table.Column<long>(type: "INTEGER", nullable: false),
                    vat_exempt_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    zero_rated_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    voids = table.Column<long>(type: "INTEGER", nullable: false),
                    returns = table.Column<long>(type: "INTEGER", nullable: false),
                    invoices = table.Column<long>(type: "INTEGER", nullable: false),
                    void_count = table.Column<long>(type: "INTEGER", nullable: false),
                    return_count = table.Column<long>(type: "INTEGER", nullable: false),
                    entry_count = table.Column<long>(type: "INTEGER", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terminal_total_balances", x => x.id);
                    table.ForeignKey(
                        name: "fk_terminal_total_balances_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "terminal_totals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    document_type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    document_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    document_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    gross_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    regular_discounts = table.Column<long>(type: "INTEGER", nullable: false),
                    special_discounts = table.Column<long>(type: "INTEGER", nullable: false),
                    vat_exemptions = table.Column<long>(type: "INTEGER", nullable: false),
                    net_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    vatable_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    vat = table.Column<long>(type: "INTEGER", nullable: false),
                    vat_exempt_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    zero_rated_sales = table.Column<long>(type: "INTEGER", nullable: false),
                    voids = table.Column<long>(type: "INTEGER", nullable: false),
                    returns = table.Column<long>(type: "INTEGER", nullable: false),
                    invoices = table.Column<int>(type: "INTEGER", nullable: false),
                    void_count = table.Column<int>(type: "INTEGER", nullable: false),
                    return_count = table.Column<int>(type: "INTEGER", nullable: false),
                    grand_total_after = table.Column<long>(type: "INTEGER", nullable: false),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terminal_totals", x => x.id);
                    table.ForeignKey(
                        name: "fk_terminal_totals_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sale_return_lines",
                columns: table => new
                {
                    line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    sale_return_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sale_line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    product_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    sku = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    unit_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    unit_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    quantity_in_base = table.Column<long>(type: "INTEGER", nullable: false),
                    restock = table.Column<bool>(type: "INTEGER", nullable: false),
                    tracks_stock = table.Column<bool>(type: "INTEGER", nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    vat = table.Column<long>(type: "INTEGER", nullable: false),
                    unit_cost = table.Column<long>(type: "INTEGER", nullable: false),
                    cost_amount = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_return_lines", x => new { x.sale_return_id, x.line_number });
                    table.ForeignKey(
                        name: "fk_sale_return_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sale_return_lines_sale_returns_sale_return_id",
                        column: x => x.sale_return_id,
                        principalTable: "sale_returns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_sale_return_lines_units_unit_id",
                        column: x => x.unit_id,
                        principalTable: "units",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sales_beneficiary_id",
                table: "sales",
                column: "beneficiary_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_device_id_invoice_number",
                table: "sales",
                columns: new[] { "device_id", "invoice_number" },
                unique: true,
                filter: "invoice_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_sale_voids_device_id_series_number",
                table: "sale_voids",
                columns: new[] { "device_id", "series_number" },
                unique: true,
                filter: "series_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_discount_beneficiaries_customer_id",
                table: "discount_beneficiaries",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_discount_beneficiaries_tenant_id_type_code_id_lookup",
                table: "discount_beneficiaries",
                columns: new[] { "tenant_id", "type_code", "id_lookup" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_series_device_id_type",
                table: "document_series",
                columns: new[] { "device_id", "type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_series_tenant_id",
                table: "document_series",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_ejournal_entries_device_id_occurred_at",
                table: "ejournal_entries",
                columns: new[] { "device_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ejournal_entries_device_id_sequence",
                table: "ejournal_entries",
                columns: new[] { "device_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ejournal_entries_document_id",
                table: "ejournal_entries",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_sale_return_lines_product_id",
                table: "sale_return_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_sale_return_lines_unit_id",
                table: "sale_return_lines",
                column: "unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_branch_id_occurred_at",
                table: "sale_returns",
                columns: new[] { "branch_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_device_id_series_number",
                table: "sale_returns",
                columns: new[] { "device_id", "series_number" },
                unique: true,
                filter: "series_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_number",
                table: "sale_returns",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_sale_id",
                table: "sale_returns",
                column: "sale_id");

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_tenant_id",
                table: "sale_returns",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_terminal_registrations_branch_id",
                table: "terminal_registrations",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_terminal_registrations_device_id_effective_from",
                table: "terminal_registrations",
                columns: new[] { "device_id", "effective_from" });

            migrationBuilder.CreateIndex(
                name: "ix_terminal_registrations_tenant_id",
                table: "terminal_registrations",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_terminal_total_balances_device_id",
                table: "terminal_total_balances",
                column: "device_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_terminal_total_balances_tenant_id",
                table: "terminal_total_balances",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_terminal_totals_device_id_occurred_at",
                table: "terminal_totals",
                columns: new[] { "device_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_terminal_totals_document_type_document_id",
                table: "terminal_totals",
                columns: new[] { "document_type", "document_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_terminal_totals_tenant_id",
                table: "terminal_totals",
                column: "tenant_id");

            migrationBuilder.AddForeignKey(
                name: "fk_sales_discount_beneficiaries_beneficiary_id",
                table: "sales",
                column: "beneficiary_id",
                principalTable: "discount_beneficiaries",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sales_discount_beneficiaries_beneficiary_id",
                table: "sales");

            migrationBuilder.DropTable(
                name: "discount_beneficiaries");

            migrationBuilder.DropTable(
                name: "document_series");

            migrationBuilder.DropTable(
                name: "ejournal_entries");

            migrationBuilder.DropTable(
                name: "sale_return_lines");

            migrationBuilder.DropTable(
                name: "terminal_registrations");

            migrationBuilder.DropTable(
                name: "terminal_total_balances");

            migrationBuilder.DropTable(
                name: "terminal_totals");

            migrationBuilder.DropTable(
                name: "sale_returns");

            migrationBuilder.DropIndex(
                name: "ix_sales_beneficiary_id",
                table: "sales");

            migrationBuilder.DropIndex(
                name: "ix_sales_device_id_invoice_number",
                table: "sales");

            migrationBuilder.DropIndex(
                name: "ix_sale_voids_device_id_series_number",
                table: "sale_voids");

            migrationBuilder.DropColumn(
                name: "beneficiary_id",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "beneficiary_name",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "buyer_address",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "buyer_name",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "buyer_tin_encrypted",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "invoice_number",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "special_discount_type",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "special_discounts",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "vat_exemptions",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "series_number",
                table: "sale_voids");

            migrationBuilder.DropColumn(
                name: "returnable",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "special_discount",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "special_kind",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "vat_exemption",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "bnpc",
                table: "products");

            migrationBuilder.DropColumn(
                name: "returnable",
                table: "products");

            migrationBuilder.DropColumn(
                name: "sc_pwd_qualified",
                table: "products");
        }
    }
}
