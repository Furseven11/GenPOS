using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S54_Deliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "deliveries",
                schema: "reporting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    supplier = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    area = table.Column<int>(type: "integer", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    items = table.Column<int>(type: "integer", nullable: false),
                    owed = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    seq = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_deliveries", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_id_document_id",
                schema: "reporting",
                table: "stock_movements",
                columns: new[] { "tenant_id", "document_id" },
                filter: "document_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_tenant_id_branch_id_seq",
                schema: "reporting",
                table: "deliveries",
                columns: new[] { "tenant_id", "branch_id", "seq" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_tenant_id_received_at",
                schema: "reporting",
                table: "deliveries",
                columns: new[] { "tenant_id", "received_at" });

            // Numbered in the stock list under its lock (docs/SPRINT-20.md). The supplier's account decides what is still to pay: payments clear the oldest delivery first,
            // and a line that was taken back doesn't count, nor does the one that took it back. DeliveryDebts does the same on a counter (DeviceToCloudTests compares them).
            migrationBuilder.Sql("""
                ALTER TABLE reporting.deliveries ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.deliveries FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.deliveries USING (tenant_id = platform.current_tenant());

                CREATE FUNCTION reporting.settle_deliveries(p_tenant uuid, p_branch uuid, p_supplier uuid)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$ BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        WITH account AS (
                            SELECT l.id, l.type, l.amount, l.due_date, l.document_id, l.occurred_at FROM reporting.supplier_ledger l
                            WHERE l.tenant_id = p_tenant AND l.branch_id = p_branch AND l.supplier_id = p_supplier
                              AND NOT EXISTS (SELECT 1 FROM reporting.supplier_ledger o WHERE o.tenant_id = p_tenant AND (o.id = l.reversal_of_id OR o.reversal_of_id = l.id))),
                        debts AS (
                            SELECT a.type, a.amount, a.due_date, a.document_id, sum(a.amount) OVER (ORDER BY a.occurred_at, a.id) AS up_to FROM account a WHERE a.amount > 0),
                        paid AS (SELECT coalesce(-sum(a.amount), 0) AS amount FROM account a WHERE a.amount < 0),
                        state AS (
                            SELECT d.document_id, d.amount AS total, d.due_date, greatest(0, least(d.amount, d.up_to - p.amount)) AS owed
                            FROM debts d CROSS JOIN paid p WHERE d.document_id IS NOT NULL AND d.type = 'Delivery')
                        UPDATE reporting.deliveries x SET supplier_id = p_supplier, total = s.total, owed = s.owed, due_date = s.due_date, seq = nextval('sync.stock_seq')
                        FROM state s
                        WHERE x.id = s.document_id AND x.tenant_id = p_tenant AND x.branch_id = p_branch AND x.cancelled_at IS NULL
                          AND (x.supplier_id, x.total, x.owed, x.due_date) IS DISTINCT FROM (p_supplier, s.total, s.owed, s.due_date);
                    END $$;

                CREATE FUNCTION reporting.file_delivery(p_id uuid, p_tenant uuid, p_branch uuid, p_device uuid, p_number text, p_supplier text, p_reference text, p_notes text,
                        p_area int, p_received timestamptz, p_total numeric, p_items int, p_owed numeric)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$
                    DECLARE v_supplier uuid;
                    BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        INSERT INTO reporting.deliveries (id, tenant_id, branch_id, device_id, number, supplier, reference, notes, area, received_at, total, items, owed, seq)
                            VALUES (p_id, p_tenant, p_branch, p_device, left(p_number, 40), left(p_supplier, 120), left(p_reference, 100), left(p_notes, 500),
                                coalesce(p_area, (SELECT m.area FROM reporting.stock_movements m WHERE m.tenant_id = p_tenant AND m.branch_id = p_branch AND m.document_id = p_id
                                    ORDER BY m.seq LIMIT 1), 1), p_received, p_total, p_items, p_owed, nextval('sync.stock_seq'))
                            ON CONFLICT (id) DO NOTHING;
                        IF FOUND THEN
                            SELECT l.supplier_id INTO v_supplier FROM reporting.supplier_ledger l
                                WHERE l.tenant_id = p_tenant AND l.branch_id = p_branch AND l.document_id = p_id AND l.type = 'Delivery' LIMIT 1;
                            IF v_supplier IS NOT NULL THEN
                                PERFORM reporting.settle_deliveries(p_tenant, p_branch, v_supplier);
                            END IF;
                        END IF;
                    END $$;

                CREATE FUNCTION reporting.cancel_delivery(p_tenant uuid, p_branch uuid, p_id uuid, p_at timestamptz)
                    RETURNS void
                    LANGUAGE plpgsql SET search_path = pg_catalog
                    AS $$ BEGIN
                        PERFORM pg_advisory_xact_lock(hashtextextended('stock:' || p_tenant::text, 0));
                        UPDATE reporting.deliveries SET cancelled_at = p_at, owed = 0, seq = nextval('sync.stock_seq')
                            WHERE id = p_id AND tenant_id = p_tenant AND branch_id = p_branch AND cancelled_at IS NULL;
                    END $$;

                REVOKE ALL ON FUNCTION reporting.file_delivery(uuid, uuid, uuid, uuid, text, text, text, text, int, timestamptz, numeric, int, numeric),
                    reporting.cancel_delivery(uuid, uuid, uuid, timestamptz), reporting.settle_deliveries(uuid, uuid, uuid) FROM PUBLIC;
                """);

            // What was received before: the portal's own deliveries, and the counters' from the uploads themselves. A cast of a text that is no id must not stop the update.
            migrationBuilder.Sql("""
                CREATE FUNCTION sync.s54_id(p text) RETURNS uuid LANGUAGE sql IMMUTABLE
                    AS $$ SELECT CASE WHEN p ~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN p::uuid END $$;
                CREATE FUNCTION sync.s54_time(p text) RETURNS timestamptz LANGUAGE sql STABLE
                    AS $$ SELECT CASE WHEN p ~ '^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|[+-]\d\d:\d\d)$' THEN regexp_replace(p, '(\.\d{6})\d+', '\1')::timestamptz END $$;

                -- A line can be taken back once (ix_supplier_ledger_reversal_of_id); should two uploads say so, the first counts.
                CREATE TABLE sync.s54_lines AS
                    SELECT x.*, row_number() OVER (PARTITION BY x.reversal_of_id ORDER BY x.received_at, x.id) AS nth FROM (
                        SELECT DISTINCT ON (1) coalesce(sync.s54_id(i.payload->>'id'), i.aggregate_id) AS id, i.tenant_id, i.received_at,
                            CASE WHEN i.payload->>'referenceType' = 'delivery' THEN sync.s54_id(i.payload->>'referenceId') END AS document_id,
                            sync.s54_id(i.payload->>'reversalOfId') AS reversal_of_id
                        FROM sync.sync_inbox i WHERE i.event_type = 'supplier_transaction.posted' AND i.processing_status = 'processed' ORDER BY 1, i.received_at) x;
                UPDATE reporting.supplier_ledger l SET document_id = x.document_id, reversal_of_id = CASE WHEN x.nth = 1 THEN x.reversal_of_id END
                    FROM sync.s54_lines x WHERE l.id = x.id AND l.tenant_id = x.tenant_id AND l.posted_by IS NULL AND (x.document_id IS NOT NULL OR x.reversal_of_id IS NOT NULL);
                CREATE TABLE sync.s54_cancelled AS
                    SELECT i.tenant_id, i.branch_id, sync.s54_id(i.payload->>'reversalOfId') AS id, min(coalesce(sync.s54_time(i.payload->>'postedAt'), i.occurred_at)) AS at FROM sync.sync_inbox i
                    WHERE i.event_type = 'inventory.document.posted' AND i.processing_status = 'processed' AND i.payload->>'reversalOfId' IS NOT NULL GROUP BY 1, 2, 3;

                CREATE TABLE sync.s54_totals AS
                    SELECT m.tenant_id, m.branch_id, m.document_id, sum(round(m.quantity_delta * m.unit_cost, 2)) AS total, count(*)::int AS items,
                        (array_agg(m.area ORDER BY m.seq))[1] AS area
                    FROM reporting.stock_movements m WHERE m.document_id IS NOT NULL AND m.type = 'Receipt' AND m.reversal_of_id IS NULL
                    GROUP BY m.tenant_id, m.branch_id, m.document_id;

                INSERT INTO reporting.deliveries (id, tenant_id, branch_id, device_id, number, supplier, reference, notes, area, received_at, cancelled_at, total, items, owed, seq)
                SELECT q.*, nextval('sync.stock_seq') FROM (
                    SELECT d.id, d.tenant_id, d.branch_id, d.device_id, left(d.number, 40), left(d.supplier, 120), left(d.reference, 100), left(d.notes, 500),
                        coalesce(d.area, t.area, 1), d.received_at, d.cancelled_at, coalesce(t.total, 0), coalesce(t.items, 0), CASE WHEN d.device_id IS NULL OR d.cancelled_at IS NOT NULL THEN 0 END
                    FROM (
                        SELECT w.id, w.tenant_id, w.branch_id, NULL::uuid AS device_id, w.number, w.supplier, w.reference, w.notes, w.area, w.posted_at AS received_at,
                            (SELECT min(r.posted_at) FROM reporting.portal_stock_documents r WHERE r.tenant_id = w.tenant_id AND r.reversal_of_id = w.id) AS cancelled_at
                        FROM reporting.portal_stock_documents w WHERE w.type = 'Delivery' AND w.reversal_of_id IS NULL
                        UNION ALL
                        (SELECT DISTINCT ON (coalesce(sync.s54_id(i.payload->>'id'), i.aggregate_id)) coalesce(sync.s54_id(i.payload->>'id'), i.aggregate_id), i.tenant_id, i.branch_id,
                            i.source_device_id, coalesce(i.payload->>'number', ''), i.payload->>'supplier', i.payload->>'reference', i.payload->>'notes',
                            CASE i.payload->>'area' WHEN 'Store' THEN 1 WHEN 'Carinderia' THEN 2 WHEN 'FastFood' THEN 4 WHEN 'Gadgets' THEN 8 END, coalesce(sync.s54_time(i.payload->>'postedAt'), i.occurred_at), c.at
                        FROM sync.sync_inbox i
                        LEFT JOIN sync.s54_cancelled c ON c.tenant_id = i.tenant_id AND c.branch_id = i.branch_id
                            AND c.id = coalesce(sync.s54_id(i.payload->>'id'), i.aggregate_id)
                        WHERE i.event_type = 'inventory.document.posted' AND i.processing_status = 'processed' AND i.payload->>'type' = 'Delivery'
                          AND i.payload->>'reversalOfId' IS NULL AND i.tenant_id IS NOT NULL AND i.branch_id IS NOT NULL
                        ORDER BY 1, i.received_at)) d
                    LEFT JOIN sync.s54_totals t ON t.tenant_id = d.tenant_id AND t.branch_id = d.branch_id AND t.document_id = d.id
                    ORDER BY d.received_at, d.id) q
                ON CONFLICT (id) DO NOTHING;

                DO $$
                DECLARE s record;
                BEGIN
                    FOR s IN SELECT DISTINCT tenant_id, branch_id, supplier_id FROM reporting.supplier_ledger WHERE document_id IS NOT NULL LOOP
                        PERFORM reporting.settle_deliveries(s.tenant_id, s.branch_id, s.supplier_id);
                    END LOOP;
                END $$;

                DROP TABLE sync.s54_totals, sync.s54_lines, sync.s54_cancelled;
                DROP FUNCTION sync.s54_id(text), sync.s54_time(text);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_movements_tenant_id_document_id",
                schema: "reporting",
                table: "stock_movements");

            migrationBuilder.Sql("""
                DROP FUNCTION reporting.file_delivery(uuid, uuid, uuid, uuid, text, text, text, text, int, timestamptz, numeric, int, numeric);
                DROP FUNCTION reporting.cancel_delivery(uuid, uuid, uuid, timestamptz);
                DROP FUNCTION reporting.settle_deliveries(uuid, uuid, uuid);
                """);

            migrationBuilder.DropTable(
                name: "deliveries",
                schema: "reporting");
        }
    }
}
