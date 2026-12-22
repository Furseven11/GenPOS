-- Database logins of the TindahanMate cloud (docs/SPRINT-11.md §3). Run as the PostgreSQL superuser, before and after the
-- migrations; running it again is safe. install.sh does both and sets the passwords. Tests run this same file.
--   tm_migrate  owns the tables and changes them; used only while installing an update
--   tm_api      the Cloud API: reads and writes rows of the signed-in device's account
--   tm_portal   the owner portal: reads rows of the signed-in owner's account, writes only what the portal changes
--   tm_support  the server's own admin commands (tm-admin.sh): sees every account, each command is audited
DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['tm_migrate', 'tm_api', 'tm_portal', 'tm_support'] LOOP
        IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('CREATE ROLE %I', r);
        END IF;
    END LOOP;
END $$;

ALTER ROLE tm_migrate LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS;
ALTER ROLE tm_support LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS;
ALTER ROLE tm_api     LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
ALTER ROLE tm_portal  LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;

DO $$ BEGIN
    EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', current_database());
    EXECUTE format('GRANT CONNECT, CREATE ON DATABASE %I TO tm_migrate', current_database());
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO tm_api, tm_portal, tm_support', current_database());
END $$;
REVOKE ALL ON SCHEMA public FROM PUBLIC;

-- Everything belongs to tm_migrate, also what an older install or a restored backup created as the superuser.
DO $$
DECLARE o record;
BEGIN
    FOR o IN SELECT nspname FROM pg_namespace WHERE nspname IN ('platform', 'organization', 'identity', 'sync', 'reporting', 'portal') LOOP
        EXECUTE format('ALTER SCHEMA %I OWNER TO tm_migrate', o.nspname);
    END LOOP;
    FOR o IN
        SELECT n.nspname, c.relname, c.relkind FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname IN ('platform', 'organization', 'identity', 'sync', 'reporting', 'portal') AND c.relkind IN ('r', 'S')
          -- a sequence that belongs to a column follows its table
          AND NOT (c.relkind = 'S' AND EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = c.oid AND d.classid = 'pg_class'::regclass
                                                                              AND d.deptype IN ('a', 'i')))
    LOOP
        EXECUTE format('ALTER %s %I.%I OWNER TO tm_migrate', CASE o.relkind WHEN 'S' THEN 'SEQUENCE' ELSE 'TABLE' END, o.nspname, o.relname);
    END LOOP;
    FOR o IN
        SELECT p.oid::regprocedure AS signature FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname IN ('platform', 'organization', 'identity', 'sync', 'reporting', 'portal')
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
       OR to_regclass('platform.store_modules') IS NULL THEN
        RETURN;
    END IF;

    FOREACH s IN ARRAY ARRAY['platform', 'organization', 'identity', 'sync', 'reporting', 'portal'] LOOP
        EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA %I FROM tm_api, tm_portal, tm_support', s);
        EXECUTE format('REVOKE ALL ON ALL SEQUENCES IN SCHEMA %I FROM tm_api, tm_portal, tm_support', s);
        EXECUTE format('GRANT USAGE ON SCHEMA %I TO tm_portal, tm_support', s);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA %I TO tm_support', s);
        EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO tm_support', s);
        EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO tm_support', s);
        IF s <> 'portal' THEN
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO tm_api', s);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA %I TO tm_api', s);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO tm_portal', s);
        END IF;
    END LOOP;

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
    REVOKE ALL ON platform.__ef_migrations_history, portal.__ef_migrations_history FROM tm_api, tm_portal, tm_support;
    REVOKE INSERT, UPDATE ON portal.audit_log FROM tm_support;

    GRANT USAGE ON SEQUENCE sync.master_seq TO tm_api, tm_portal;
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
END $$;
