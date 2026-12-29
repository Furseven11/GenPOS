using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S39_ServiceStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_balances_branch_id_product_id",
                table: "stock_balances");

            migrationBuilder.AddColumn<int>(
                name: "area",
                table: "stock_transfers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "area",
                table: "stock_movements",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "area",
                table: "stock_documents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "to_area",
                table: "stock_documents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "area",
                table: "stock_balances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "area",
                table: "price_lists",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "areas",
                table: "categories",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Every service keeps its own stock from now on (docs/SPRINT-39.md). What is here goes to the product's own service: the Store when it is sold
            // there, else the first service of the branch that uses it (ServiceRules.Home). Quantities, costs and history stay as they are.
            migrationBuilder.Sql("""
                CREATE TABLE s39_active AS SELECT b.id AS branch_id, COALESCE((
                    SELECT CASE WHEN json_extract(s.value, '$.stores."' || lower(b.id) || '".store') THEN 1 ELSE 0 END
                         | CASE WHEN json_extract(s.value, '$.stores."' || lower(b.id) || '".food') THEN 2 ELSE 0 END
                         | CASE WHEN json_extract(s.value, '$.stores."' || lower(b.id) || '".fastFood') THEN 4 ELSE 0 END
                         | CASE WHEN json_extract(s.value, '$.stores."' || lower(b.id) || '".gadgets') THEN 8 ELSE 0 END
                    FROM business_settings s WHERE s.tenant_id = b.tenant_id AND s.key = 'modules'
                        AND json_type(s.value, '$.stores."' || lower(b.id) || '"') = 'object'
                    ORDER BY s.version DESC LIMIT 1), 15) AS active
                FROM branches b;
                """);
            migrationBuilder.Sql("""
                CREATE TABLE s39_home AS SELECT a.branch_id, p.id AS product_id,
                    CASE WHEN (p.areas & a.active) <> 0 THEN (p.areas & a.active) & -(p.areas & a.active)
                         WHEN p.areas <> 0 THEN p.areas & -p.areas ELSE 1 END AS area
                FROM s39_active a CROSS JOIN products p;
                """);
            migrationBuilder.Sql("CREATE UNIQUE INDEX s39_home_key ON s39_home (branch_id, product_id);");
            foreach (var table in new[] { "stock_movements", "stock_balances" })
            {
                migrationBuilder.Sql($"UPDATE {table} SET area = COALESCE((SELECT h.area FROM s39_home h WHERE h.branch_id = {table}.branch_id AND h.product_id = {table}.product_id), 1);");
            }

            migrationBuilder.Sql("DROP TABLE s39_home;");
            migrationBuilder.Sql("DROP TABLE s39_active;");

            // An older version skipped prices of a service and the service of a stock change, so both lists are read once more; what is here is left alone.
            migrationBuilder.Sql("DELETE FROM app_settings WHERE key = 'sync.pull_cursor';");
            migrationBuilder.Sql("DELETE FROM sync_cursors WHERE stream = 'stock';");

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_branch_id_product_id_area",
                table: "stock_balances",
                columns: new[] { "branch_id", "product_id", "area" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_balances_branch_id_product_id_area",
                table: "stock_balances");

            migrationBuilder.DropColumn(
                name: "area",
                table: "stock_transfers");

            migrationBuilder.DropColumn(
                name: "area",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "area",
                table: "stock_documents");

            migrationBuilder.DropColumn(
                name: "to_area",
                table: "stock_documents");

            migrationBuilder.DropColumn(
                name: "area",
                table: "stock_balances");

            migrationBuilder.DropColumn(
                name: "area",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "areas",
                table: "categories");

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_branch_id_product_id",
                table: "stock_balances",
                columns: new[] { "branch_id", "product_id" },
                unique: true);
        }
    }
}
