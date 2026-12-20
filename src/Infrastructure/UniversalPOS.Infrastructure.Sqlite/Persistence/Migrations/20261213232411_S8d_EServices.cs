using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S8d_EServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "service_wallets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    balance = table.Column<long>(type: "INTEGER", nullable: false),
                    entry_count = table.Column<long>(type: "INTEGER", nullable: false),
                    updated_at = table.Column<string>(type: "TEXT", nullable: false),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_wallets", x => x.id);
                    table.ForeignKey(
                        name: "fk_service_wallets_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_wallets_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "service_transactions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    provider_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    provider_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    wallet_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    wallet_code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    account_protected = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    account_last4 = table.Column<string>(type: "TEXT", maxLength: 4, nullable: true),
                    customer_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    fee = table.Column<long>(type: "INTEGER", nullable: false),
                    fee_deducted = table.Column<bool>(type: "INTEGER", nullable: false),
                    commission = table.Column<long>(type: "INTEGER", nullable: false),
                    reference = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    fee_sale_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    fee_series_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    voided_at = table.Column<string>(type: "TEXT", nullable: true),
                    voided_by = table.Column<Guid>(type: "TEXT", nullable: true),
                    void_reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    row_version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_transactions", x => x.id);
                    table.ForeignKey(
                        name: "fk_service_transactions_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_transactions_sales_fee_sale_id",
                        column: x => x.fee_sale_id,
                        principalTable: "sales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_transactions_service_wallets_wallet_id",
                        column: x => x.wallet_id,
                        principalTable: "service_wallets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_transactions_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "service_wallet_ledger",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    tenant_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    branch_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    wallet_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    device_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    user_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    balance_after = table.Column<long>(type: "INTEGER", nullable: false),
                    reference_type = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    reference_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    reference_number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    occurred_at = table.Column<string>(type: "TEXT", nullable: false),
                    approved_by = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_wallet_ledger", x => x.id);
                    table.ForeignKey(
                        name: "fk_service_wallet_ledger_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_wallet_ledger_service_wallets_wallet_id",
                        column: x => x.wallet_id,
                        principalTable: "service_wallets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_wallet_ledger_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_service_transactions_branch_id_occurred_at",
                table: "service_transactions",
                columns: new[] { "branch_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_service_transactions_fee_sale_id",
                table: "service_transactions",
                column: "fee_sale_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_transactions_number",
                table: "service_transactions",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_service_transactions_reference",
                table: "service_transactions",
                column: "reference");

            migrationBuilder.CreateIndex(
                name: "ix_service_transactions_tenant_id",
                table: "service_transactions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_transactions_wallet_id",
                table: "service_transactions",
                column: "wallet_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_wallet_ledger_branch_id",
                table: "service_wallet_ledger",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_wallet_ledger_reference_type_reference_id",
                table: "service_wallet_ledger",
                columns: new[] { "reference_type", "reference_id" });

            migrationBuilder.CreateIndex(
                name: "ix_service_wallet_ledger_tenant_id",
                table: "service_wallet_ledger",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_wallet_ledger_wallet_id_occurred_at",
                table: "service_wallet_ledger",
                columns: new[] { "wallet_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_service_wallets_branch_id_code",
                table: "service_wallets",
                columns: new[] { "branch_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_service_wallets_tenant_id",
                table: "service_wallets",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "service_transactions");

            migrationBuilder.DropTable(
                name: "service_wallet_ledger");

            migrationBuilder.DropTable(
                name: "service_wallets");
        }
    }
}
