namespace UniversalPOS.Infrastructure.Postgres.Provider.Migrations;

/// <summary>
/// Sprint 17's additions to <see cref="ProviderFunctions"/>, by the same rules: service facts only. Part of the S17_ProviderAdminPage
/// migration: never change it after release, add a new migration.
/// </summary>
internal static class ProviderAdminFunctions
{
    public const string Create = """
        -- Next to client_list: when somebody of the client last signed in to their portal, and the provider's own contact notes.
        CREATE FUNCTION provider.client_contacts() RETURNS TABLE (account_id uuid, last_sign_in timestamptz, owner_name text, phone text)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$
                WITH seen AS (SELECT g.user_id, max(g.at) AS at FROM portal.audit_log g
                              WHERE g.action IN ('portal.signed_in', 'portal.setup_finished') GROUP BY g.user_id)
                SELECT a.id, (SELECT max(s.at) FROM portal."AspNetUsers" u JOIN seen s ON s.user_id = u.id WHERE u.account_id = a.id OR u.tenant_id = a.tenant_id),
                       nullif(c.owner_name, '')::text, nullif(c.phone, '')::text
                FROM platform.accounts a LEFT JOIN provider.clients c ON c.account_id = a.id
            $$;

        -- What went wrong and for whom. The text of an upload's error can hold a value out of the record, so it is turned into
        -- one of a few fixed words here, before it leaves the database.
        CREATE FUNCTION provider.problem_list()
            RETURNS TABLE (kind text, account_id uuid, client_number integer, business text, device text, what text, reason text, count integer, at timestamptz)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$
                WITH who AS (SELECT a.id, a.tenant_id, a.client_number, coalesce(t.name, nullif(c.business_name, ''), a.owner_email)::text AS business
                             FROM platform.accounts a LEFT JOIN platform.tenants t ON t.id = a.tenant_id LEFT JOIN provider.clients c ON c.account_id = a.id),
                parked AS (SELECT i.source_device_id, i.received_at,
                                  CASE WHEN i.event_type ~ '^[a-z][a-z0-9_.]{0,59}$' THEN i.event_type::text ELSE 'other' END AS what,
                                  CASE WHEN i.error LIKE 'Unreadable record%' THEN 'unreadable'
                                       WHEN i.error LIKE 'The database refused%' THEN 'refused'
                                       WHEN i.error LIKE '%another account%' OR i.error LIKE '%another store%' OR i.error LIKE '%another device%' THEN 'wrong_owner'
                                       WHEN i.error LIKE 'Received without%' THEN 'no_owner'
                                       ELSE 'incomplete' END AS reason
                           FROM sync.sync_inbox i WHERE i.processing_status = 'parked')
                SELECT 'upload', w.id, w.client_number, w.business, d.device_name::text, p.what, p.reason, count(*)::integer, max(p.received_at)
                    FROM parked p JOIN identity.devices d ON d.id = p.source_device_id JOIN who w ON w.tenant_id = d.tenant_id
                    GROUP BY w.id, w.client_number, w.business, d.id, d.device_name, p.what, p.reason
                UNION ALL
                SELECT e.source::text, w.id, w.client_number, w.business, NULL, e.place::text, e.kind::text, sum(e.count)::integer, max(e.last_at)
                    FROM platform.server_errors e LEFT JOIN who w ON w.tenant_id = e.tenant_id WHERE e.last_at > now() - interval '30 days'
                    GROUP BY e.source, w.id, w.client_number, w.business, e.place, e.kind
                UNION ALL
                SELECT 'email', w.id, w.client_number, w.business, NULL, i.email::text, '', 1, i.created_at
                    FROM portal.owner_invites i JOIN who w ON w.id = i.account_id
                    WHERE i.by_email AND i.sent_at IS NULL AND i.closed_at IS NULL AND i.expires_at > now() AND i.created_at < now() - interval '15 minutes'
                UNION ALL
                SELECT 'locked', w.id, w.client_number, w.business, NULL, u.email::text, '', 1, now()
                    FROM portal."AspNetUsers" u JOIN who w ON w.id = u.account_id OR w.tenant_id = u.tenant_id WHERE u.lockout_end > now()
            $$;

        CREATE FUNCTION provider.stopped_features() RETURNS TABLE (module text, stopped_at timestamptz)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$ SELECT f.module::text, f.stopped_at FROM platform.stopped_features f $$;

        -- The kinds of selling are refused here too: a client with only that one could not sell at all.
        CREATE FUNCTION provider.set_feature_stopped(p_module text, p_stopped boolean) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ BEGIN
                IF p_stopped THEN
                    IF p_module IN ('store', 'food', 'fastfood', 'gadgets') THEN RAISE EXCEPTION 'A way of selling can not be stopped for everyone.'; END IF;
                    INSERT INTO platform.stopped_features (module, stopped_at) VALUES (p_module, now()) ON CONFLICT DO NOTHING;
                ELSE
                    DELETE FROM platform.stopped_features WHERE module = p_module;
                END IF;
                RETURN FOUND;
            END $$;
        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA provider FROM PUBLIC;
        """;

    public const string Drop = """
        DROP FUNCTION provider.set_feature_stopped(text, boolean), provider.stopped_features(), provider.problem_list(), provider.client_contacts();
        """;
}
