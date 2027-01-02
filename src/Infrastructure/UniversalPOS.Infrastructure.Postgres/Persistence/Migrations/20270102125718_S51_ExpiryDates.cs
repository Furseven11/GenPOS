using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S51_ExpiryDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "expiry_days",
                schema: "sync",
                table: "stock_rules",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.CreateTable(
                name: "stock_expiries",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    area = table.Column<int>(type: "integer", nullable: false),
                    expires_on = table.Column<DateOnly>(type: "date", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    movement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    seq = table.Column<long>(type: "bigint", nullable: false),
                    used_up = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_expiries", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_tenant_id_branch_id_expires_on",
                schema: "reporting",
                table: "stock_expiries",
                columns: new[] { "tenant_id", "branch_id", "expires_on" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_tenant_id_branch_id_product_id",
                schema: "reporting",
                table: "stock_expiries",
                columns: new[] { "tenant_id", "branch_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_expiries_tenant_id_branch_id_seq",
                schema: "reporting",
                table: "stock_expiries",
                columns: new[] { "tenant_id", "branch_id", "seq" },
                unique: true);

            // Numbered in the stock list under its lock (docs/SPRINT-20.md). A known date only gets closed, once; the service is found as for a stock change.
            migrationBuilder.Sql("""
                ALTER TABLE reporting.stock_expiries ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.stock_expiries FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.stock_expiries USING (tenant_id = platform.current_tenant());

                CREATE FUNCTION reporting.file_stock_expiry(p_id uuid, p_tenant uuid, p_branch uuid, p_product uuid, p_area int, p_expires date, p_quantity numeric,
                        p_movement uuid, p_document uuid, p_created timestamptz, p_closed timestamptz)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$ BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        INSERT INTO reporting.stock_expiries AS x (id, tenant_id, branch_id, product_id, area, expires_on, quantity, movement_id, document_id, created_at,
                                closed_at, seq, used_up)
                            VALUES (p_id, p_tenant, p_branch, p_product, coalesce(p_area, reporting.home_service(p_tenant, p_branch, p_product)), p_expires, p_quantity,
                                p_movement, p_document, p_created, p_closed, nextval('sync.stock_seq'), false)
                            ON CONFLICT (id) DO UPDATE SET closed_at = excluded.closed_at, seq = excluded.seq
                                WHERE x.branch_id = excluded.branch_id AND x.closed_at IS NULL AND excluded.closed_at IS NOT NULL;
                    END $$;

                CREATE FUNCTION sync.set_expiry_days(p_tenant uuid, p_branch uuid, p_days int, p_at timestamptz)
                    RETURNS void
                    LANGUAGE sql SET search_path = pg_catalog
                    AS $$
                        INSERT INTO sync.stock_rules (tenant_id, branch_id, last_piece_on, almost_out, offline_needs_manager, updated_by, updated_by_device, updated_at, expiry_days)
                            VALUES (p_tenant, p_branch, false, 5, false, '00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000', p_at, p_days)
                            ON CONFLICT (tenant_id, branch_id) DO UPDATE SET expiry_days = excluded.expiry_days
                    $$;

                REVOKE ALL ON FUNCTION reporting.file_stock_expiry(uuid, uuid, uuid, uuid, int, date, numeric, uuid, uuid, timestamptz, timestamptz),
                    sync.set_expiry_days(uuid, uuid, int, timestamptz) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION reporting.file_stock_expiry(uuid, uuid, uuid, uuid, int, date, numeric, uuid, uuid, timestamptz, timestamptz);
                DROP FUNCTION sync.set_expiry_days(uuid, uuid, int, timestamptz);
                """);
            migrationBuilder.DropTable(
                name: "stock_expiries",
                schema: "reporting");

            migrationBuilder.DropColumn(
                name: "expiry_days",
                schema: "sync",
                table: "stock_rules");
        }
    }
}
