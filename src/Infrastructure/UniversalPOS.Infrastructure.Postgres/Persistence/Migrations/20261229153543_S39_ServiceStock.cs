using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S39_ServiceStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "pk_stock_levels",
                schema: "reporting",
                table: "stock_levels");

            migrationBuilder.DropPrimaryKey(
                name: "pk_stock_holds",
                schema: "sync",
                table: "stock_holds");

            migrationBuilder.DropPrimaryKey(
                name: "pk_stock_balances",
                schema: "reporting",
                table: "stock_balances");

            migrationBuilder.AddColumn<int>(
                name: "area",
                schema: "reporting",
                table: "stock_movements",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "area",
                schema: "reporting",
                table: "stock_levels",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "area",
                schema: "sync",
                table: "stock_holds",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "area",
                schema: "reporting",
                table: "stock_balances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "area",
                schema: "reporting",
                table: "portal_stock_documents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "to_area",
                schema: "reporting",
                table: "portal_stock_documents",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "store_services",
                schema: "reporting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    areas = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_store_services", x => new { x.tenant_id, x.branch_id });
                });

            // Every service keeps its own stock from now on. The rules are those of ServiceRules (Domain): the Store when the product is used there, else the
            // first service of the branch that uses it. Counters from before upload no service; their changes go to that same place.
            migrationBuilder.Sql("""
                ALTER TABLE reporting.store_services ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.store_services FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.store_services USING (tenant_id = platform.current_tenant());

                INSERT INTO reporting.store_services (tenant_id, branch_id, areas, updated_at)
                SELECT DISTINCT ON (i.tenant_id, i.branch_id) i.tenant_id, i.branch_id,
                    CASE WHEN i.payload->'choice'->>'store' = 'true' THEN 1 ELSE 0 END + CASE WHEN i.payload->'choice'->>'food' = 'true' THEN 2 ELSE 0 END
                    + CASE WHEN i.payload->'choice'->>'fastFood' = 'true' THEN 4 ELSE 0 END + CASE WHEN i.payload->'choice'->>'gadgets' = 'true' THEN 8 ELSE 0 END, i.occurred_at
                FROM sync.sync_inbox i
                WHERE i.event_type = 'settings.modules.updated' AND i.processing_status = 'processed' AND jsonb_typeof(i.payload->'choice') = 'object'
                ORDER BY i.tenant_id, i.branch_id, i.occurred_at DESC, i.id DESC;

                CREATE FUNCTION reporting.product_services(p_payload jsonb) RETURNS int LANGUAGE sql IMMUTABLE SET search_path = pg_catalog
                    AS $$
                    SELECT CASE WHEN n.named <> 0 THEN n.named WHEN p_payload->>'type' = 'Menu' THEN 6
                        WHEN coalesce(p_payload->>'serialTracking', '') NOT IN ('', 'None') THEN 8 ELSE 1 END
                    FROM (SELECT coalesce(bit_or(CASE btrim(a) WHEN 'Store' THEN 1 WHEN 'Carinderia' THEN 2 WHEN 'FastFood' THEN 4 WHEN 'Gadgets' THEN 8 WHEN 'All' THEN 15
                              ELSE 0 END), 0) AS named FROM unnest(string_to_array(p_payload->>'areas', ',')) a) n
                    $$;

                CREATE FUNCTION reporting.home_service(p_tenant uuid, p_branch uuid, p_product uuid) RETURNS int LANGUAGE plpgsql STABLE SET search_path = pg_catalog
                    AS $$
                    DECLARE v_areas int; v_active int; v_usable int;
                    BEGIN
                        v_areas := coalesce((SELECT reporting.product_services(m.payload) FROM sync.master_records m
                            WHERE m.tenant_id = p_tenant AND m.kind = 'product' AND m.id = p_product), 1);
                        v_active := coalesce((SELECT s.areas FROM reporting.store_services s WHERE s.tenant_id = p_tenant AND s.branch_id = p_branch), 15)
                            & ~coalesce((SELECT bit_or(CASE o.module WHEN 'store' THEN 1 WHEN 'food' THEN 2 WHEN 'fastfood' THEN 4 WHEN 'gadgets' THEN 8 ELSE 0 END)
                                FROM platform.store_modules o WHERE o.tenant_id = p_tenant AND o.branch_id = p_branch AND NOT o.enabled), 0);
                        v_usable := CASE WHEN v_areas & v_active <> 0 THEN v_areas & v_active ELSE v_areas END;
                        RETURN v_usable & -v_usable;
                    END $$;

                CREATE TABLE reporting.s39_home AS
                    SELECT k.tenant_id, k.branch_id, k.product_id, reporting.home_service(k.tenant_id, k.branch_id, k.product_id) AS area
                    FROM (SELECT tenant_id, branch_id, product_id FROM reporting.stock_movements UNION SELECT tenant_id, branch_id, product_id FROM reporting.stock_levels) k;
                UPDATE reporting.stock_movements x SET area = h.area FROM reporting.s39_home h
                    WHERE h.tenant_id = x.tenant_id AND h.branch_id = x.branch_id AND h.product_id = x.product_id;
                UPDATE reporting.stock_levels x SET area = h.area FROM reporting.s39_home h
                    WHERE h.tenant_id = x.tenant_id AND h.branch_id = x.branch_id AND h.product_id = x.product_id;
                UPDATE reporting.stock_balances x SET area = h.area FROM reporting.s39_home h
                    WHERE h.tenant_id = x.tenant_id AND h.branch_id = x.branch_id AND h.product_id = x.product_id;
                DROP TABLE reporting.s39_home;
                DELETE FROM sync.stock_holds; -- what is in carts right now; the counters send it again

                ALTER TABLE reporting.stock_movements ALTER COLUMN area DROP DEFAULT;
                ALTER TABLE reporting.stock_levels ALTER COLUMN area DROP DEFAULT;
                ALTER TABLE reporting.stock_balances ALTER COLUMN area DROP DEFAULT;
                ALTER TABLE sync.stock_holds ALTER COLUMN area DROP DEFAULT;

                DROP FUNCTION reporting.file_stock_movement(uuid, uuid, uuid, uuid, text, numeric, numeric, timestamptz, uuid, uuid, uuid, numeric, uuid, text, uuid);
                DROP FUNCTION reporting.file_stock_level(uuid, uuid, uuid, numeric, bigint, timestamptz);
                DROP FUNCTION reporting.apply_stock_balance(uuid, uuid, uuid, text, numeric, numeric, boolean);

                CREATE FUNCTION reporting.apply_stock_balance(p_tenant uuid, p_branch uuid, p_product uuid, p_area int, p_type text, p_delta numeric, p_cost numeric,
                        p_reversal boolean) RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$
                    DECLARE v_on numeric; v_avg numeric; v_new numeric;
                    BEGIN
                        INSERT INTO reporting.stock_balances (tenant_id, branch_id, product_id, area, on_hand, average_cost, movement_count)
                            VALUES (p_tenant, p_branch, p_product, p_area, 0, 0, 0) ON CONFLICT DO NOTHING;
                        SELECT on_hand, average_cost INTO v_on, v_avg FROM reporting.stock_balances
                            WHERE tenant_id = p_tenant AND branch_id = p_branch AND product_id = p_product AND area = p_area FOR UPDATE;
                        v_new := v_on + p_delta;
                        IF p_delta > 0 THEN
                            IF p_cost > 0 OR p_type IN ('Opening', 'Receipt', 'TransferIn', 'ConversionIn') THEN
                                v_avg := CASE WHEN v_on <= 0 THEN p_cost ELSE round((round(v_on * v_avg, 4) + p_delta * p_cost) / v_new, 4) END;
                            END IF;
                        ELSIF (p_reversal OR p_type = 'TransferIn') AND v_new > 0 THEN
                            v_avg := round(greatest(0, round(v_on * v_avg, 4) + p_delta * p_cost) / v_new, 4);
                        END IF;
                        UPDATE reporting.stock_balances SET on_hand = v_new, average_cost = v_avg, movement_count = movement_count + 1
                            WHERE tenant_id = p_tenant AND branch_id = p_branch AND product_id = p_product AND area = p_area;
                    END $$;

                CREATE FUNCTION reporting.file_stock_movement(p_id uuid, p_tenant uuid, p_branch uuid, p_product uuid, p_type text, p_delta numeric, p_cost numeric,
                        p_occurred timestamptz, p_device uuid, p_user uuid, p_unit uuid, p_entered numeric, p_document uuid, p_reason text, p_reversal uuid, p_area int)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$
                    DECLARE v_area int;
                    BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        -- What is taken back goes where it came from, also when the product moved to another service meanwhile.
                        v_area := coalesce(p_area,
                            (SELECT m.area FROM reporting.stock_movements m WHERE m.tenant_id = p_tenant AND m.id = p_reversal),
                            reporting.home_service(p_tenant, p_branch, p_product));
                        INSERT INTO reporting.stock_movements (id, tenant_id, branch_id, product_id, area, type, quantity_delta, unit_cost, occurred_at, seq, device_id,
                                user_id, unit_id, quantity_entered, document_id, reason, reversal_of_id)
                            VALUES (p_id, p_tenant, p_branch, p_product, v_area, p_type, p_delta, p_cost, p_occurred, nextval('sync.stock_seq'), p_device,
                                p_user, p_unit, p_entered, p_document, p_reason, p_reversal)
                            ON CONFLICT DO NOTHING;
                        IF FOUND THEN
                            PERFORM reporting.apply_stock_balance(p_tenant, p_branch, p_product, v_area, p_type, p_delta, p_cost, p_reversal IS NOT NULL);
                        END IF;
                    END $$;

                CREATE FUNCTION reporting.file_stock_level(p_tenant uuid, p_branch uuid, p_product uuid, p_level numeric, p_row_version bigint, p_received timestamptz,
                        p_area int)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$ BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        INSERT INTO reporting.stock_levels AS l (tenant_id, branch_id, product_id, area, reorder_level, row_version, seq, set_at)
                            VALUES (p_tenant, p_branch, p_product, coalesce(p_area, reporting.home_service(p_tenant, p_branch, p_product)), p_level, p_row_version,
                                nextval('sync.stock_seq'), p_received)
                            ON CONFLICT (tenant_id, branch_id, product_id, area) DO UPDATE
                                SET reorder_level = excluded.reorder_level, row_version = excluded.row_version, seq = excluded.seq, set_at = excluded.set_at
                                WHERE l.set_at < excluded.set_at OR (l.set_at = excluded.set_at AND l.row_version < excluded.row_version);
                    END $$;
                """);

            migrationBuilder.AddPrimaryKey(
                name: "pk_stock_levels",
                schema: "reporting",
                table: "stock_levels",
                columns: new[] { "tenant_id", "branch_id", "product_id", "area" });

            migrationBuilder.AddPrimaryKey(
                name: "pk_stock_holds",
                schema: "sync",
                table: "stock_holds",
                columns: new[] { "tenant_id", "branch_id", "device_id", "product_id", "area", "movement_id" });

            migrationBuilder.AddPrimaryKey(
                name: "pk_stock_balances",
                schema: "reporting",
                table: "stock_balances",
                columns: new[] { "tenant_id", "branch_id", "product_id", "area" });

            // The keys must be there before the functions run; the rights come again with db-roles.sql.
            migrationBuilder.Sql("""
                REVOKE ALL ON FUNCTION reporting.product_services(jsonb), reporting.home_service(uuid, uuid, uuid),
                    reporting.apply_stock_balance(uuid, uuid, uuid, int, text, numeric, numeric, boolean),
                    reporting.file_stock_movement(uuid, uuid, uuid, uuid, text, numeric, numeric, timestamptz, uuid, uuid, uuid, numeric, uuid, text, uuid, int),
                    reporting.file_stock_level(uuid, uuid, uuid, numeric, bigint, timestamptz, int) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Stock of several services can't be put back into one. Restore the backup made before the update.");
    }
}
