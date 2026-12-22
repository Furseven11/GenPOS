using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S11_AccountSeparation : Migration
    {
        // Sprint 11 Step 1: PostgreSQL itself keeps accounts apart (docs/SPRINT-11.md §3, docs/DATABASE.md).
        // Every table that holds an account's rows gets row-level security, also for the table owner (FORCE). The account
        // comes from the setting tm.tenant_id, which TenantSession sets from the signed-in device or owner. Not set = no rows.
        private static readonly string[] TenantTables =
        [
            "organization.business_profiles", "organization.branches",
            "identity.devices", "identity.device_credentials",
            "sync.sync_inbox", "sync.master_records", "sync.master_conflicts", "sync.master_aliases", "sync.terminal_states",
            "sync.counter_continuations",
            "reporting.sales", "reporting.sale_payments", "reporting.sale_returns", "reporting.stock_movements", "reporting.stock_levels",
            "reporting.products", "reporting.units", "reporting.categories", "reporting.customers", "reporting.customer_ledger",
            "reporting.suppliers", "reporting.supplier_ledger", "reporting.services", "reporting.expenses", "reporting.z_readings",
        ];

        /// <summary>Tables without tenant_id: the row belongs to the account of its parent, which has its own policy.</summary>
        private static readonly (string Table, string Rule)[] OtherTables =
        [
            ("platform.tenants", "id = platform.current_tenant()"),
            // An unused code is found by its hash before the account is known (enrolment): whoever holds the code may read that one row.
            ("identity.activation_codes", "tenant_id = platform.current_tenant() OR code_hash = NULLIF(current_setting('tm.code_hash', true), '')"),
            ("identity.device_refresh_tokens", "EXISTS (SELECT 1 FROM identity.devices d WHERE d.id = device_id)"),
            ("identity.device_nonces", "EXISTS (SELECT 1 FROM identity.devices d WHERE d.id = device_id)"),
            ("sync.master_filed_events", "EXISTS (SELECT 1 FROM sync.sync_inbox i WHERE i.id = inbox_id)"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Rows received before Sprint 10 have no account; their device tells which one it is.
            migrationBuilder.Sql("""
                UPDATE sync.sync_inbox i SET tenant_id = d.tenant_id FROM identity.devices d
                WHERE i.tenant_id IS NULL AND d.id = i.source_device_id;

                CREATE FUNCTION platform.current_tenant() RETURNS uuid LANGUAGE sql STABLE
                    AS $$ SELECT NULLIF(current_setting('tm.tenant_id', true), '')::uuid $$;
                """);

            foreach (var table in TenantTables)
            {
                migrationBuilder.Sql(Protect(table, "tenant_id = platform.current_tenant()"));
            }

            foreach (var (table, rule) in OtherTables)
            {
                migrationBuilder.Sql(Protect(table, rule));
            }

            // The few questions that must be asked before the account is known. Each returns the least it can, runs as the
            // migration login, and is the only way for the API and portal logins to look across accounts.
            migrationBuilder.Sql("""
                CREATE FUNCTION identity.tenant_of_device(p_device uuid) RETURNS uuid
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ SELECT tenant_id FROM identity.devices WHERE id = p_device $$;

                CREATE FUNCTION platform.business_clash(p_tenant uuid, p_code text) RETURNS text
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ SELECT CASE WHEN EXISTS (SELECT 1 FROM platform.tenants WHERE id = p_tenant) THEN 'id'
                                      WHEN EXISTS (SELECT 1 FROM platform.tenants WHERE code = p_code) THEN 'code' END $$;

                -- Oldest waiting first; only the account ids, never the records.
                CREATE FUNCTION sync.tenants_with_pending(p_max integer) RETURNS SETOF uuid
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ SELECT tenant_id FROM sync.sync_inbox WHERE processing_status = 'pending' AND tenant_id IS NOT NULL
                          GROUP BY tenant_id ORDER BY min(received_at) LIMIT p_max $$;

                REVOKE ALL ON FUNCTION identity.tenant_of_device(uuid), platform.business_clash(uuid, text), sync.tenants_with_pending(integer)
                    FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION sync.tenants_with_pending(integer);
                DROP FUNCTION platform.business_clash(uuid, text);
                DROP FUNCTION identity.tenant_of_device(uuid);
                """);
            foreach (var table in OtherTables.Select(t => t.Table).Concat(TenantTables))
            {
                migrationBuilder.Sql($"""
                    DROP POLICY own_account ON {table};
                    ALTER TABLE {table} NO FORCE ROW LEVEL SECURITY;
                    ALTER TABLE {table} DISABLE ROW LEVEL SECURITY;
                    """);
            }

            migrationBuilder.Sql("DROP FUNCTION platform.current_tenant();");
        }

        private static string Protect(string table, string rule) => $"""
            ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
            ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
            CREATE POLICY own_account ON {table} USING ({rule}) WITH CHECK ({rule});
            """;
    }
}
