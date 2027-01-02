-- Database logins of the TindahanMate cloud (docs/SPRINT-11.md §3). Run as the PostgreSQL superuser, before and after the
-- migrations; running it again is safe. install.sh does both and sets the passwords. Tests run this same file.
--   tm_migrate  owns the tables and changes them; used only while installing an update
--   tm_api      the Cloud API: reads and writes rows of the signed-in device's account
--   tm_portal   the owner portal: reads rows of the signed-in owner's account, writes only what the portal changes
--   tm_support  the server's own admin commands (tm-admin.sh): sees every account, each command is audited
--   tm_provider the provider portal (docs/SPRINT-16.md): no rights on any client's table, only its own functions
--   tm_visit    the provider looking at one client's reports, read only, and only while that client's owner allows it
SET client_min_messages = warning;
DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['tm_migrate', 'tm_api', 'tm_portal', 'tm_support', 'tm_provider', 'tm_visit'] LOOP
        IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('CREATE ROLE %I', r);
        END IF;
    END LOOP;
END $$;

ALTER ROLE tm_migrate LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS;
ALTER ROLE tm_support LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS;
ALTER ROLE tm_api     LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
ALTER ROLE tm_portal  LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
ALTER ROLE tm_provider LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 6;
ALTER ROLE tm_visit   LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 4;
ALTER ROLE tm_visit   SET default_transaction_read_only = on;

DO $$ BEGIN
    EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', current_database());
    EXECUTE format('GRANT CONNECT, CREATE ON DATABASE %I TO tm_migrate', current_database());
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO tm_api, tm_portal, tm_support, tm_provider, tm_visit', current_database());
END $$;
REVOKE ALL ON SCHEMA public FROM PUBLIC;

-- Everything belongs to tm_migrate, also what an older install or a restored backup created as the superuser.
DO $$
DECLARE o record;
BEGIN
    FOR o IN SELECT nspname FROM pg_namespace WHERE nspname IN ('platform', 'organization', 'identity', 'sync', 'reporting', 'portal', 'provider') LOOP
        EXECUTE format('ALTER SCHEMA %I OWNER TO tm_migrate', o.nspname);
    END LOOP;
    FOR o IN
        SELECT n.nspname, c.relname, c.relkind FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname IN ('platform', 'organization', 'identity', 'sync', 'reporting', 'portal', 'provider') AND c.relkind IN ('r', 'S')
          -- a sequence that belongs to a column follows its table
          AND NOT (c.relkind = 'S' AND EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = c.oid AND d.classid = 'pg_class'::regclass
                                                                              AND d.deptype IN ('a', 'i')))
    LOOP
        EXECUTE format('ALTER %s %I.%I OWNER TO tm_migrate', CASE o.relkind WHEN 'S' THEN 'SEQUENCE' ELSE 'TABLE' END, o.nspname, o.relname);
    END LOOP;
    FOR o IN
        SELECT p.oid::regprocedure AS signature FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname IN ('platform', 'organization', 'identity', 'sync', 'reporting', 'portal', 'provider')
    LOOP
        EXECUTE format('ALTER FUNCTION %s OWNER TO tm_migrate', o.signature);
    END LOOP;
END $$;

-- Rights: start from nothing each time, then give exactly this. (Skipped on a new database until the migrations have run.)
DO $$
DECLARE s text;
BEGIN
    IF to_regprocedure('platform.current_tenant()') IS NULL OR to_regclass('portal.audit_log') IS NULL
       OR to_regprocedure('portal.lock_audit()') IS NULL
       OR to_regprocedure('platform.current_account()') IS NULL
       OR to_regprocedure('platform.open_trial(uuid, text, timestamptz)') IS NULL OR to_regclass('portal.sign_ups') IS NULL
       OR to_regclass('platform.store_modules') IS NULL
       OR to_regprocedure('platform.visit_open()') IS NULL OR to_regclass('portal.owner_invites') IS NULL OR to_regclass('provider.clients') IS NULL
       OR to_regclass('platform.server_errors') IS NULL OR to_regclass('reporting.stock_balances') IS NULL
       OR to_regclass('sync.stock_holds') IS NULL OR to_regclass('reporting.portal_stock_documents') IS NULL
       OR to_regclass('reporting.delivery_drafts') IS NULL OR to_regclass('reporting.device_log') IS NULL
       OR to_regclass('reporting.store_services') IS NULL OR to_regclass('sync.order_holds') IS NULL
       OR to_regclass('reporting.stock_expiries') IS NULL OR to_regclass('reporting.deliveries') IS NULL
       OR NOT EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('reporting.products') AND attname = 'deleted_at' AND NOT attisdropped) THEN
        RETURN;
    END IF;

    FOREACH s IN ARRAY ARRAY['platform', 'organization', 'identity', 'sync', 'reporting', 'portal', 'provider'] LOOP
        EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA %I FROM tm_api, tm_portal, tm_support, tm_provider, tm_visit', s);
        EXECUTE format('REVOKE ALL ON ALL SEQUENCES IN SCHEMA %I FROM tm_api, tm_portal, tm_support, tm_provider, tm_visit', s);
        EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA %I FROM tm_provider, tm_visit', s);
        EXECUTE format('GRANT USAGE ON SCHEMA %I TO tm_support', s);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA %I TO tm_support', s);
        EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO tm_support', s);
        EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO tm_support', s);
        IF s <> 'provider' THEN
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO tm_portal', s);
        END IF;
        IF s NOT IN ('portal', 'provider') THEN
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO tm_api', s);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA %I TO tm_api', s);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO tm_portal', s);
        END IF;
    END LOOP;

    -- The API clears a device's own spent and expired sign-in challenges when it issues a new one, so the table stays small.
    GRANT DELETE ON identity.device_nonces TO tm_api;

    -- Plans and accounts are only changed by support and by start_account; nobody reads which devices had a trial.
    REVOKE INSERT, UPDATE ON platform.plans, platform.accounts FROM tm_api;
    -- Modules (docs/SPRINT-12.md): bought ones are changed by support only, the switches per store by the owner on the portal.
    REVOKE INSERT, UPDATE ON platform.account_modules, platform.store_modules FROM tm_api;
    GRANT INSERT, UPDATE ON platform.store_modules TO tm_portal;
    REVOKE ALL ON platform.trial_devices FROM tm_api, tm_portal;
    GRANT EXECUTE ON FUNCTION platform.current_account() TO tm_api, tm_portal;
    GRANT EXECUTE ON FUNCTION platform.start_account(uuid, uuid, text, timestamptz) TO tm_api;
    -- Sign-up and the notices to the server owner (docs/SPRINT-11.md §5).
    GRANT EXECUTE ON FUNCTION platform.open_trial(uuid, text, timestamptz), platform.take_end_notices(timestamptz, integer) TO tm_portal;

    -- Nobody but tm_migrate touches the migration history; the audit log only grows, through append_audit.
    REVOKE ALL ON platform.__ef_migrations_history, portal.__ef_migrations_history, provider.__ef_migrations_history FROM tm_api, tm_portal, tm_support;
    REVOKE INSERT, UPDATE ON portal.audit_log FROM tm_support;

    GRANT USAGE ON SEQUENCE sync.master_seq TO tm_api, tm_portal;
    -- Shared stock (docs/SPRINT-20.md): numbered and added up by the filing functions, which run with the caller's own rights.
    GRANT USAGE ON SEQUENCE sync.stock_seq TO tm_api, tm_portal;
    -- Since docs/SPRINT-39.md every service of a branch has its own; home_service says which one when a counter does not.
    GRANT EXECUTE ON FUNCTION reporting.product_services(jsonb), reporting.home_service(uuid, uuid, uuid),
        reporting.apply_stock_balance(uuid, uuid, uuid, int, text, numeric, numeric, boolean),
        reporting.file_stock_movement(uuid, uuid, uuid, uuid, text, numeric, numeric, timestamptz, uuid, uuid, uuid, numeric, uuid, text, uuid, int),
        reporting.file_stock_level(uuid, uuid, uuid, numeric, bigint, timestamptz, int),
        reporting.file_stock_expiry(uuid, uuid, uuid, uuid, int, date, numeric, uuid, uuid, timestamptz, timestamptz),
        sync.set_expiry_days(uuid, uuid, int, timestamptz),
        reporting.file_delivery(uuid, uuid, uuid, uuid, text, text, text, text, int, timestamptz, numeric, int, numeric),
        reporting.cancel_delivery(uuid, uuid, uuid, timestamptz), reporting.settle_deliveries(uuid, uuid, uuid) TO tm_api, tm_portal;
    -- Deliveries (docs/SPRINT-54.md): written down through the functions; afterwards only what is still to pay and the day it was cancelled change.
    GRANT INSERT, UPDATE ON reporting.deliveries TO tm_portal;
    -- Expiration dates (docs/SPRINT-51.md): written down or closed through the function; the lists note what is sold out. Days of warning per branch.
    GRANT INSERT, UPDATE ON reporting.stock_expiries, sync.stock_rules TO tm_portal;
    -- The owner's own stock changes and new products (docs/SPRINT-23.md). Movements and documents are only ever added.
    GRANT INSERT ON reporting.stock_movements, reporting.portal_stock_documents, reporting.products, reporting.categories, reporting.units TO tm_portal;
    -- What a branch owes a supplier (docs/SPRINT-29.md): lines are only ever added.
    GRANT INSERT ON reporting.supplier_ledger TO tm_portal;
    GRANT UPDATE ON reporting.categories, reporting.units TO tm_portal; -- a unit for a second size of a pack (docs/SPRINT-53.md)
    -- Transfers made, received or settled on the portal (docs/SPRINT-37.md): steps are only ever added.
    GRANT INSERT ON sync.transfer_events TO tm_portal;
    -- Serial numbers received, sent or corrected on the portal (docs/SPRINT-38.md): also only ever added.
    GRANT INSERT ON sync.store_events, reporting.serial_entries TO tm_portal;
    GRANT INSERT, UPDATE ON reporting.stock_balances, reporting.stock_levels TO tm_portal;
    GRANT INSERT, UPDATE ON reporting.customers, reporting.suppliers, organization.branches TO tm_portal;
    -- What the owner deletes and no record ever used (docs/SPRINT-28.md). Sales, stock movements and ledgers can't be deleted by anybody.
    GRANT DELETE ON reporting.products, reporting.categories, reporting.customers, reporting.suppliers, reporting.stock_levels, sync.master_records,
        sync.master_conflicts TO tm_portal;
    REVOKE INSERT, UPDATE ON reporting.portal_stock_documents FROM tm_api;
    -- Unfinished deliveries (docs/SPRINT-32.md): the portal's notes, not records. Nobody else writes them.
    GRANT INSERT, UPDATE, DELETE ON reporting.delivery_drafts TO tm_portal;
    REVOKE INSERT, UPDATE ON reporting.delivery_drafts FROM tm_api;
    -- The counters' logs (docs/SPRINT-35.md): the API adds lines, the owner reads them, nobody changes one.
    REVOKE UPDATE ON reporting.device_log FROM tm_api, tm_support;
    -- Last-piece check (docs/SPRINT-21.md): holds are short notes of a till's cart, not records, and are cleared by the API.
    GRANT DELETE ON sync.stock_holds TO tm_api;
    -- QR orders (docs/SPRINT-48.md): the owner sets branches and posters on the portal. The API only reads them, and notes which counter has which order
    -- and what it holds. The two searches by a secret run before the business is known and give out one row.
    GRANT INSERT, UPDATE ON sync.order_branches, sync.order_posters TO tm_portal;
    REVOKE INSERT, UPDATE ON sync.order_branches, sync.order_posters FROM tm_api;
    GRANT DELETE ON sync.order_links, sync.order_holds TO tm_api;
    GRANT EXECUTE ON FUNCTION sync.find_order_poster(text), sync.find_order_link(text, timestamptz) TO tm_api;
    GRANT EXECUTE ON FUNCTION platform.current_tenant() TO tm_api, tm_portal;
    GRANT EXECUTE ON FUNCTION identity.tenant_of_device(uuid), platform.business_clash(uuid, text), sync.tenants_with_pending(integer) TO tm_api;

    GRANT INSERT, UPDATE ON identity.activation_codes TO tm_portal;
    GRANT UPDATE ON identity.device_credentials, identity.device_refresh_tokens, sync.sync_inbox, reporting.products TO tm_portal;
    GRANT INSERT, UPDATE ON sync.master_records TO tm_portal;
    GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA portal TO tm_portal;
    GRANT DELETE ON portal."AspNetUserClaims", portal."AspNetUserLogins", portal."AspNetUserRoles", portal."AspNetUserTokens" TO tm_support;
    REVOKE ALL ON portal.__ef_migrations_history FROM tm_portal;
    REVOKE INSERT, UPDATE, DELETE ON portal.audit_log FROM tm_portal;
    GRANT USAGE ON ALL SEQUENCES IN SCHEMA portal TO tm_portal;
    GRANT EXECUTE ON FUNCTION portal.lock_audit(), portal.append_audit(uuid, uuid, text, text, timestamptz, text, text) TO tm_portal;

    -- Support visits (docs/SPRINT-16.md): the owner answers through the functions; nobody writes the table, also not support.
    REVOKE ALL ON platform.support_visits FROM tm_api;
    REVOKE INSERT, UPDATE ON platform.support_visits FROM tm_support;
    GRANT EXECUTE ON FUNCTION platform.answer_visit(uuid, uuid, boolean), platform.end_visit(uuid) TO tm_portal;

    -- Features off for everyone and the count of errors (docs/SPRINT-17.md): written only through functions. Clients' logins can see
    -- what is off, never the errors.
    REVOKE INSERT, UPDATE ON platform.stopped_features FROM tm_api, tm_support;
    REVOKE ALL ON platform.server_errors FROM tm_api, tm_portal;
    REVOKE INSERT, UPDATE ON platform.server_errors FROM tm_support;
    GRANT EXECUTE ON FUNCTION platform.log_error(text, uuid, text, text) TO tm_api, tm_portal;

    -- The provider portal: its own sign-in and notes, and the functions in its schema. Accounts of its people are made on the
    -- server (tm-admin.sh provider-user), so a break-in there can't add one.
    GRANT USAGE ON SCHEMA provider, portal TO tm_provider;
    GRANT SELECT, UPDATE ON provider."AspNetUsers" TO tm_provider;
    GRANT SELECT, INSERT, UPDATE, DELETE ON provider."AspNetUserTokens" TO tm_provider;
    GRANT SELECT ON provider."AspNetUserClaims", provider."AspNetUserLogins" TO tm_provider;
    GRANT SELECT, INSERT, UPDATE ON provider.clients TO tm_provider;
    GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA provider TO tm_provider;
    GRANT EXECUTE ON FUNCTION portal.lock_audit() TO tm_provider;
    GRANT DELETE ON provider."AspNetUserClaims", provider."AspNetUserLogins", provider."AspNetUserTokens" TO tm_support;

    -- Looking at one client's reports: these columns only. No customers, staff, uploads, prices or keys.
    GRANT USAGE ON SCHEMA platform, organization, identity, reporting TO tm_visit;
    GRANT EXECUTE ON FUNCTION platform.current_tenant(), platform.visit_open() TO tm_visit;
    GRANT SELECT (id, tenant_id, code, name, time_zone, status) ON organization.branches TO tm_visit;
    GRANT SELECT (id, tenant_id, branch_id, device_name) ON identity.devices TO tm_visit;
    GRANT SELECT (id, tenant_id, branch_id, device_id, number, series_number, occurred_at, gross, discounts, total, vat, order_type, line_count,
        voided_at, void_number, cost_total, channel_commission) ON reporting.sales TO tm_visit;
    GRANT SELECT ON reporting.sale_payments, reporting.sale_returns, reporting.stock_movements, reporting.stock_levels, reporting.z_readings,
        reporting.units TO tm_visit;
    GRANT SELECT (id, tenant_id, branch_id, spent_on, amount, voided_at) ON reporting.expenses TO tm_visit;
    GRANT SELECT (id, tenant_id, sku, name, type, base_unit_id, is_active, deleted_at) ON reporting.products TO tm_visit;
    -- On top of "own business only": nothing at all without an allowed, running visit. Every table of this login gets it.
    FOR s IN SELECT format('%I.%I', n.nspname, c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE c.relkind = 'r' AND n.nspname <> 'pg_catalog' AND n.nspname <> 'information_schema'
               AND has_any_column_privilege('tm_visit', c.oid, 'SELECT') LOOP
        EXECUTE format('DROP POLICY IF EXISTS owner_allows_visit ON %s', s);
        EXECUTE format('CREATE POLICY owner_allows_visit ON %s AS RESTRICTIVE TO tm_visit USING ((SELECT platform.visit_open()))', s);
    END LOOP;
END $$;
