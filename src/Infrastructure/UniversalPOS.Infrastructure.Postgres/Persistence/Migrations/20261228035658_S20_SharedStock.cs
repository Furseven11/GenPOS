using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S20_SharedStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "stock_seq",
                schema: "sync");

            migrationBuilder.AddColumn<Guid>(
                name: "device_id",
                schema: "reporting",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "document_id",
                schema: "reporting",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "quantity_entered",
                schema: "reporting",
                table: "stock_movements",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reason",
                schema: "reporting",
                table: "stock_movements",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reversal_of_id",
                schema: "reporting",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "seq",
                schema: "reporting",
                table: "stock_movements",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "unit_id",
                schema: "reporting",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "user_id",
                schema: "reporting",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "seq",
                schema: "reporting",
                table: "stock_levels",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "set_at",
                schema: "reporting",
                table: "stock_levels",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.CreateTable(
                name: "stock_balances",
                schema: "reporting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    on_hand = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    average_cost = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    movement_count = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_balances", x => new { x.tenant_id, x.branch_id, x.product_id });
                });

            // Shared stock (docs/SPRINT-20.md). A movement is filed by one function: it takes the business's lock, gives the next number,
            // and updates the store's balance only when the movement is new. So numbers never appear out of order and nothing counts twice.
            // The cost rule is the same as StockBalance.ApplyRemote on the devices (SharedStockCostTests compares the two).
            migrationBuilder.Sql("""
                ALTER TABLE reporting.stock_balances ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.stock_balances FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.stock_balances USING (tenant_id = platform.current_tenant());

                CREATE FUNCTION reporting.apply_stock_balance(p_tenant uuid, p_branch uuid, p_product uuid, p_type text, p_delta numeric, p_cost numeric,
                        p_reversal boolean) RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$
                    DECLARE v_on numeric; v_avg numeric; v_new numeric;
                    BEGIN
                        INSERT INTO reporting.stock_balances (tenant_id, branch_id, product_id, on_hand, average_cost, movement_count)
                            VALUES (p_tenant, p_branch, p_product, 0, 0, 0) ON CONFLICT DO NOTHING;
                        SELECT on_hand, average_cost INTO v_on, v_avg FROM reporting.stock_balances
                            WHERE tenant_id = p_tenant AND branch_id = p_branch AND product_id = p_product FOR UPDATE;
                        v_new := v_on + p_delta;
                        IF p_delta > 0 THEN
                            IF p_cost > 0 OR p_type IN ('Opening', 'Receipt', 'TransferIn', 'ConversionIn') THEN
                                v_avg := CASE WHEN v_on <= 0 THEN p_cost ELSE round((round(v_on * v_avg, 4) + p_delta * p_cost) / v_new, 4) END;
                            END IF;
                        ELSIF (p_reversal OR p_type = 'TransferIn') AND v_new > 0 THEN
                            v_avg := round(greatest(0, round(v_on * v_avg, 4) + p_delta * p_cost) / v_new, 4);
                        END IF;
                        UPDATE reporting.stock_balances SET on_hand = v_new, average_cost = v_avg, movement_count = movement_count + 1
                            WHERE tenant_id = p_tenant AND branch_id = p_branch AND product_id = p_product;
                    END $$;

                CREATE FUNCTION reporting.file_stock_movement(p_id uuid, p_tenant uuid, p_branch uuid, p_product uuid, p_type text, p_delta numeric, p_cost numeric,
                        p_occurred timestamptz, p_device uuid, p_user uuid, p_unit uuid, p_entered numeric, p_document uuid, p_reason text, p_reversal uuid)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$ BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        INSERT INTO reporting.stock_movements (id, tenant_id, branch_id, product_id, type, quantity_delta, unit_cost, occurred_at, seq, device_id,
                                user_id, unit_id, quantity_entered, document_id, reason, reversal_of_id)
                            VALUES (p_id, p_tenant, p_branch, p_product, p_type, p_delta, p_cost, p_occurred, nextval('sync.stock_seq'), p_device,
                                p_user, p_unit, p_entered, p_document, p_reason, p_reversal)
                            ON CONFLICT DO NOTHING;
                        IF FOUND THEN
                            PERFORM reporting.apply_stock_balance(p_tenant, p_branch, p_product, p_type, p_delta, p_cost, p_reversal IS NOT NULL);
                        END IF;
                    END $$;

                CREATE FUNCTION reporting.file_stock_level(p_tenant uuid, p_branch uuid, p_product uuid, p_level numeric, p_row_version bigint, p_received timestamptz)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$ BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        INSERT INTO reporting.stock_levels AS l (tenant_id, branch_id, product_id, reorder_level, row_version, seq, set_at)
                            VALUES (p_tenant, p_branch, p_product, p_level, p_row_version, nextval('sync.stock_seq'), p_received)
                            ON CONFLICT (tenant_id, branch_id, product_id) DO UPDATE
                                SET reorder_level = excluded.reorder_level, row_version = excluded.row_version, seq = excluded.seq, set_at = excluded.set_at
                                WHERE l.set_at < excluded.set_at OR (l.set_at = excluded.set_at AND l.row_version < excluded.row_version);
                    END $$;
                REVOKE ALL ON FUNCTION reporting.apply_stock_balance(uuid, uuid, uuid, text, numeric, numeric, boolean),
                    reporting.file_stock_movement(uuid, uuid, uuid, uuid, text, numeric, numeric, timestamptz, uuid, uuid, uuid, numeric, uuid, text, uuid),
                    reporting.file_stock_level(uuid, uuid, uuid, numeric, bigint, timestamptz) FROM PUBLIC;
                """);

            // What was filed before: the details come from the uploads themselves, the order from when it happened.
            migrationBuilder.Sql("""
                CREATE FUNCTION sync.s20_id(p text) RETURNS uuid LANGUAGE sql IMMUTABLE
                    AS $$ SELECT CASE WHEN p ~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN p::uuid END $$;

                CREATE TABLE sync.s20_movements AS
                SELECT DISTINCT ON (sync.s20_id(m.value->>'id')) sync.s20_id(m.value->>'id') AS id, i.source_device_id AS device_id,
                       coalesce(sync.s20_id(i.payload->>'userId'), sync.s20_id(i.payload->>'postedBy'), sync.s20_id(i.payload->>'sentBy')) AS user_id,
                       sync.s20_id(m.value->>'unitId') AS unit_id,
                       CASE WHEN jsonb_typeof(m.value->'quantityEntered') = 'number' THEN (m.value->>'quantityEntered')::numeric END AS quantity_entered,
                       coalesce(sync.s20_id(i.payload->>'transferId'), sync.s20_id(i.payload->>'jobId'), sync.s20_id(i.payload->>'id'), i.aggregate_id) AS document_id,
                       left(m.value->>'reason', 30) AS reason, sync.s20_id(m.value->>'reversalOfId') AS reversal_of_id
                FROM sync.sync_inbox i
                CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(i.payload->'movements') = 'array' THEN i.payload->'movements' ELSE '[]' END) m
                WHERE i.processing_status = 'processed' AND sync.s20_id(m.value->>'id') IS NOT NULL
                ORDER BY sync.s20_id(m.value->>'id'), i.received_at;

                UPDATE reporting.stock_movements s SET device_id = o.device_id, user_id = o.user_id, unit_id = o.unit_id, quantity_entered = o.quantity_entered,
                       document_id = o.document_id, reason = o.reason, reversal_of_id = o.reversal_of_id
                FROM sync.s20_movements o WHERE o.id = s.id;

                DROP TABLE sync.s20_movements;
                DROP FUNCTION sync.s20_id(text);

                WITH ordered AS (SELECT id, row_number() OVER (ORDER BY occurred_at, id) AS n FROM reporting.stock_movements)
                UPDATE reporting.stock_movements s SET seq = o.n FROM ordered o WHERE o.id = s.id;

                WITH ordered AS (SELECT tenant_id, branch_id, product_id, row_number() OVER (ORDER BY tenant_id, branch_id, product_id) AS n FROM reporting.stock_levels)
                UPDATE reporting.stock_levels l SET seq = o.n + (SELECT count(*) FROM reporting.stock_movements), set_at = coalesce(
                    (SELECT max(i.received_at) FROM sync.sync_inbox i WHERE i.processing_status = 'processed' AND i.event_type = 'inventory.reorder_level.set'
                        AND i.tenant_id = l.tenant_id AND i.branch_id = l.branch_id AND i.payload->>'productId' = l.product_id::text), 'epoch')
                FROM ordered o WHERE o.tenant_id = l.tenant_id AND o.branch_id = l.branch_id AND o.product_id = l.product_id;

                SELECT setval('sync.stock_seq', 1 + (SELECT count(*) FROM reporting.stock_movements) + (SELECT count(*) FROM reporting.stock_levels));

                DO $$
                DECLARE m record;
                BEGIN
                    FOR m IN SELECT * FROM reporting.stock_movements ORDER BY seq LOOP
                        PERFORM reporting.apply_stock_balance(m.tenant_id, m.branch_id, m.product_id, m.type, m.quantity_delta, m.unit_cost, m.reversal_of_id IS NOT NULL);
                    END LOOP;
                END $$;

                -- Quantity prices were kept but not shared; file them now.
                UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL
                WHERE processing_status = 'processed' AND event_type = 'catalog.price_breaks.set';
                """);

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_id_branch_id_seq",
                schema: "reporting",
                table: "stock_movements",
                columns: new[] { "tenant_id", "branch_id", "seq" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION reporting.file_stock_movement(uuid, uuid, uuid, uuid, text, numeric, numeric, timestamptz, uuid, uuid, uuid, numeric, uuid, text, uuid);
                DROP FUNCTION reporting.file_stock_level(uuid, uuid, uuid, numeric, bigint, timestamptz);
                DROP FUNCTION reporting.apply_stock_balance(uuid, uuid, uuid, text, numeric, numeric, boolean);
                """);

            migrationBuilder.DropTable(
                name: "stock_balances",
                schema: "reporting");

            migrationBuilder.DropIndex(
                name: "ix_stock_movements_tenant_id_branch_id_seq",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "device_id",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "document_id",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "quantity_entered",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "reason",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "reversal_of_id",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "seq",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "unit_id",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "user_id",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "seq",
                schema: "reporting",
                table: "stock_levels");

            migrationBuilder.DropColumn(
                name: "set_at",
                schema: "reporting",
                table: "stock_levels");

            migrationBuilder.DropSequence(
                name: "stock_seq",
                schema: "sync");
        }
    }
}
