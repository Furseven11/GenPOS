namespace UniversalPOS.Infrastructure.Postgres.Provider.Migrations;

/// <summary>
/// Everything the provider portal can see or do about clients, and nothing else (docs/SECURITY.md §6). Its login tm_provider has
/// no rights on the clients' tables: it can only call these functions, which run as the migration login. None of them returns
/// sales, stock, products, prices, customers, staff, passwords or authenticator keys. Part of the S16_Provider migration:
/// never change it after release, add a new migration.
/// </summary>
internal static class ProviderFunctions
{
    public const string Create = """
        CREATE FUNCTION provider.device_list()
            RETURNS TABLE (id uuid, account_id uuid, client_number integer, business text, store_id uuid, store text, name text, platform text,
                app_version text, last_upload_at timestamptz, parked integer, blocked boolean, blocked_at timestamptz)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$
                WITH uploads AS (SELECT source_device_id, max(received_at) AS last, count(*) FILTER (WHERE processing_status = 'parked') AS parked
                                 FROM sync.sync_inbox GROUP BY source_device_id)
                SELECT d.id, a.id, a.client_number, t.name::text, b.id, b.name::text, d.device_name::text, d.platform::text, d.app_version::text,
                       u.last, coalesce(u.parked, 0)::integer, coalesce(c.status = 'Revoked', false), c.revoked_at
                FROM identity.devices d
                JOIN platform.accounts a ON a.tenant_id = d.tenant_id
                JOIN platform.tenants t ON t.id = d.tenant_id
                JOIN organization.branches b ON b.id = d.branch_id
                LEFT JOIN identity.device_credentials c ON c.device_id = d.id
                LEFT JOIN uploads u ON u.source_device_id = d.id
            $$;

        CREATE FUNCTION provider.client_list()
            RETURNS TABLE (account_id uuid, client_number integer, tenant_id uuid, business_code text, business text, owner_email text, plan_code text,
                plan_name text, is_trial boolean, grace_days integer, plan_days integer, plan_max_stores integer, plan_max_devices integer,
                max_stores integer, max_devices integer, suspended boolean, created_at timestamptz, started_at timestamptz, ends_at timestamptz,
                stores integer, devices integer, parked integer, last_upload_at timestamptz, has_owner boolean)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$
                WITH dev AS (SELECT l.account_id, count(*) FILTER (WHERE NOT l.blocked) AS active, sum(l.parked) AS parked, max(l.last_upload_at) AS last
                             FROM provider.device_list() l GROUP BY l.account_id)
                SELECT a.id, a.client_number, a.tenant_id, t.code::text, coalesce(t.name, nullif(c.business_name, ''))::text, a.owner_email::text,
                       p.code::text, p.name::text, p.is_trial, p.grace_days, p.duration_days, p.max_stores, p.max_devices, a.max_stores, a.max_devices,
                       a.status <> 'Active', a.created_at, a.started_at, a.ends_at,
                       (SELECT count(*)::integer FROM organization.branches b WHERE b.tenant_id = a.tenant_id AND b.status = 'Active'),
                       coalesce(d.active, 0)::integer, coalesce(d.parked, 0)::integer, d.last,
                       EXISTS (SELECT 1 FROM portal."AspNetUsers" u WHERE u.account_id = a.id OR u.tenant_id = a.tenant_id)
                FROM platform.accounts a
                JOIN platform.plans p ON p.code = a.plan_code
                LEFT JOIN platform.tenants t ON t.id = a.tenant_id
                LEFT JOIN provider.clients c ON c.account_id = a.id
                LEFT JOIN dev d ON d.account_id = a.id
            $$;

        CREATE FUNCTION provider.plan_list()
            RETURNS TABLE (code text, name text, max_stores integer, max_devices integer, features text[], duration_days integer, grace_days integer,
                is_trial boolean, clients integer)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$ SELECT p.code::text, p.name::text, p.max_stores, p.max_devices, p.features, p.duration_days, p.grace_days, p.is_trial,
                         (SELECT count(*)::integer FROM platform.accounts a WHERE a.plan_code = p.code) FROM platform.plans p $$;

        CREATE FUNCTION provider.client_modules(p_account uuid) RETURNS TABLE (module text, included boolean, ends_at timestamptz)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$ SELECT m.module::text, m.included, m.ends_at FROM platform.account_modules m WHERE m.account_id = p_account $$;

        -- Who can sign in to the client's own portal. Never a password, a key or a session.
        CREATE FUNCTION provider.client_owners(p_account uuid)
            RETURNS TABLE (id uuid, email text, name text, authenticator boolean, google boolean, locked boolean, last_sign_in timestamptz)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$
                SELECT u.id, u.email::text, u.display_name::text, u.two_factor_enabled AND NOT u.must_finish_setup,
                       EXISTS (SELECT 1 FROM portal."AspNetUserLogins" l WHERE l.user_id = u.id AND l.login_provider = 'Google'),
                       coalesce(u.lockout_end > now(), false),
                       (SELECT max(g.at) FROM portal.audit_log g WHERE g.user_id = u.id AND g.action IN ('portal.signed_in', 'portal.setup_finished'))
                FROM portal."AspNetUsers" u JOIN platform.accounts a ON a.id = p_account AND (u.account_id = a.id OR u.tenant_id = a.tenant_id)
            $$;

        CREATE FUNCTION provider.client_invites(p_account uuid)
            RETURNS TABLE (id uuid, user_id uuid, email text, by_email boolean, created_at timestamptz, expires_at timestamptz, sent_at timestamptz)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$ SELECT i.id, i.user_id, i.email::text, i.by_email, i.created_at, i.expires_at, i.sent_at FROM portal.owner_invites i
                  WHERE i.account_id = p_account AND i.closed_at IS NULL AND i.expires_at > now() $$;

        CREATE FUNCTION provider.client_visits(p_account uuid)
            RETURNS TABLE (id uuid, reason text, requested_by text, requested_at timestamptz, request_ends_at timestamptz, answered_at timestamptz,
                allowed boolean, open_until timestamptz, ended_at timestamptz, ended_by text)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$ SELECT v.id, v.reason::text, v.requested_by::text, v.requested_at, v.request_ends_at, v.answered_at, v.allowed, v.open_until,
                         v.ended_at, v.ended_by::text
                  FROM platform.support_visits v JOIN platform.accounts a ON a.tenant_id = v.tenant_id WHERE a.id = p_account $$;

        -- The provider's own actions only; what owners do in their portal stays theirs. p_client is the number in front of each line.
        CREATE FUNCTION provider.activity(p_client text, p_max integer) RETURNS TABLE (id bigint, action text, detail text, at timestamptz)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
            AS $$ SELECT g.id, g.action::text, g.detail::text, g.at FROM portal.audit_log g
                  WHERE g.action LIKE 'provider.%' AND (p_client IS NULL OR g.detail LIKE p_client || ' %') ORDER BY g.id DESC LIMIT least(p_max, 500) $$;

        -- ---- Changes ----
        CREATE FUNCTION provider.add_client(p_account uuid, p_plan text, p_email text, p_ends timestamptz, p_stores integer, p_devices integer,
            p_now timestamptz) RETURNS integer
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ DECLARE n integer; BEGIN
                IF EXISTS (SELECT 1 FROM platform.accounts WHERE owner_email = lower(p_email))
                   OR EXISTS (SELECT 1 FROM portal."AspNetUsers" WHERE normalized_email = upper(p_email)) THEN
                    RETURN NULL;
                END IF;
                INSERT INTO platform.accounts (id, plan_code, status, owner_email, created_at, ends_at, max_stores, max_devices)
                    VALUES (p_account, p_plan, 'Active', lower(p_email), p_now, p_ends, p_stores, p_devices) RETURNING client_number INTO n;
                RETURN n;
            END $$;

        CREATE FUNCTION provider.set_service(p_account uuid, p_plan text, p_ends timestamptz, p_stores integer, p_devices integer) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ BEGIN
                UPDATE platform.accounts SET plan_code = p_plan, ends_at = p_ends, max_stores = p_stores, max_devices = p_devices WHERE id = p_account;
                RETURN FOUND;
            END $$;

        CREATE FUNCTION provider.set_suspended(p_account uuid, p_suspended boolean) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ BEGIN
                UPDATE platform.accounts SET status = CASE WHEN p_suspended THEN 'Suspended' ELSE 'Active' END WHERE id = p_account;
                RETURN FOUND;
            END $$;

        -- p_included null = as the plan has it.
        CREATE FUNCTION provider.set_module(p_account uuid, p_module text, p_included boolean, p_ends timestamptz, p_now timestamptz) RETURNS void
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ BEGIN
                IF p_included IS NULL THEN
                    DELETE FROM platform.account_modules WHERE account_id = p_account AND module = p_module;
                ELSE
                    INSERT INTO platform.account_modules AS m (account_id, module, included, ends_at, updated_at)
                        VALUES (p_account, p_module, p_included, p_ends, p_now)
                        ON CONFLICT (account_id, module) DO UPDATE SET included = p_included, ends_at = p_ends, updated_at = p_now;
                END IF;
            END $$;

        CREATE FUNCTION provider.block_device(p_device uuid, p_reason text, p_now timestamptz) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ BEGIN
                UPDATE identity.device_credentials SET status = 'Revoked', revoked_at = p_now, revoked_reason = left(p_reason, 200)
                    WHERE device_id = p_device AND status <> 'Revoked';
                IF NOT FOUND THEN RETURN false; END IF;
                UPDATE identity.device_refresh_tokens SET revoked_at = p_now WHERE device_id = p_device AND revoked_at IS NULL;
                RETURN true;
            END $$;

        -- A link the provider may pass on: only for a new client without a business and without a sign-in, so there is nothing
        -- behind it yet. The owner's portal refuses it once the client has records.
        CREATE FUNCTION provider.invite_new_owner(p_id uuid, p_account uuid, p_name text, p_code_hash text) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ DECLARE v_email text; BEGIN
                SELECT a.owner_email INTO v_email FROM platform.accounts a WHERE a.id = p_account AND a.tenant_id IS NULL
                    AND NOT EXISTS (SELECT 1 FROM portal."AspNetUsers" u WHERE u.account_id = a.id) FOR UPDATE;
                IF v_email IS NULL OR length(p_code_hash) < 40 THEN RETURN false; END IF;
                UPDATE portal.owner_invites SET closed_at = now() WHERE account_id = p_account AND closed_at IS NULL;
                INSERT INTO portal.owner_invites (id, account_id, email, display_name, code_hash, by_email, created_at, expires_at)
                    VALUES (p_id, p_account, v_email, p_name, p_code_hash, false, now(), now() + interval '72 hours');
                RETURN true;
            END $$;

        -- A new sign-in for an owner who has one, or whose business has records: the owner's portal makes the link and emails it
        -- to the address the owner already has. The provider never sees it.
        CREATE FUNCTION provider.email_owner_link(p_id uuid, p_account uuid, p_user uuid) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ DECLARE v_email text; v_name text; BEGIN
                IF p_user IS NULL THEN
                    SELECT a.owner_email, '' INTO v_email, v_name FROM platform.accounts a WHERE a.id = p_account
                        AND NOT EXISTS (SELECT 1 FROM portal."AspNetUsers" u WHERE u.account_id = a.id OR u.tenant_id = a.tenant_id);
                ELSE
                    SELECT u.email, u.display_name INTO v_email, v_name FROM portal."AspNetUsers" u
                        JOIN platform.accounts a ON a.id = p_account AND (u.account_id = a.id OR u.tenant_id = a.tenant_id) WHERE u.id = p_user;
                END IF;
                IF v_email IS NULL THEN RETURN false; END IF;
                UPDATE portal.owner_invites SET closed_at = now() WHERE account_id = p_account AND user_id IS NOT DISTINCT FROM p_user AND closed_at IS NULL;
                INSERT INTO portal.owner_invites (id, account_id, user_id, email, display_name, by_email, created_at, expires_at)
                    VALUES (p_id, p_account, p_user, lower(v_email), v_name, true, now(), now() + interval '72 hours');
                RETURN true;
            END $$;

        -- One request at a time. It gives nothing: only the owner's answer in their own portal opens the records.
        CREATE FUNCTION provider.request_visit(p_id uuid, p_account uuid, p_by text, p_reason text) RETURNS text
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ DECLARE v_tenant uuid; BEGIN
                SELECT a.tenant_id INTO v_tenant FROM platform.accounts a WHERE a.id = p_account FOR UPDATE;
                IF v_tenant IS NULL THEN RETURN 'no_records'; END IF;
                IF length(trim(p_reason)) < 5 THEN RETURN 'no_reason'; END IF;
                UPDATE platform.support_visits SET ended_at = coalesce(open_until, request_ends_at), ended_by = 'time'
                    WHERE tenant_id = v_tenant AND ended_at IS NULL AND coalesce(open_until, request_ends_at) <= now();
                IF EXISTS (SELECT 1 FROM platform.support_visits WHERE tenant_id = v_tenant AND ended_at IS NULL) THEN RETURN 'open'; END IF;
                INSERT INTO platform.support_visits (id, tenant_id, reason, requested_by, requested_at, request_ends_at)
                    VALUES (p_id, v_tenant, left(trim(p_reason), 300), p_by, now(), now() + interval '3 days');
                RETURN 'asked';
            END $$;

        CREATE FUNCTION provider.end_visit(p_account uuid) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ BEGIN
                UPDATE platform.support_visits v SET ended_at = now(), ended_by = 'provider' FROM platform.accounts a
                    WHERE a.id = p_account AND v.tenant_id = a.tenant_id AND v.ended_at IS NULL;
                RETURN FOUND;
            END $$;

        -- The provider's lines in the one audit chain. It can't write lines that look like somebody else's.
        CREATE FUNCTION provider.append_audit(p_tenant uuid, p_user uuid, p_action text, p_detail text, p_at timestamptz, p_prev text, p_hash text)
            RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
            AS $$ BEGIN
                IF p_action NOT LIKE 'provider.%' THEN RAISE EXCEPTION 'Not a provider action.'; END IF;
                PERFORM portal.append_audit(p_tenant, p_user, p_action, p_detail, p_at, p_prev, p_hash);
            END $$;

        ALTER TABLE provider.clients ADD CONSTRAINT fk_clients_accounts_account_id FOREIGN KEY (account_id) REFERENCES platform.accounts (id);
        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA provider FROM PUBLIC;
        """;

    public const string Drop = """
        ALTER TABLE provider.clients DROP CONSTRAINT fk_clients_accounts_account_id;
        DROP FUNCTION provider.append_audit(uuid, uuid, text, text, timestamptz, text, text), provider.end_visit(uuid),
            provider.request_visit(uuid, uuid, text, text), provider.email_owner_link(uuid, uuid, uuid), provider.invite_new_owner(uuid, uuid, text, text),
            provider.block_device(uuid, text, timestamptz), provider.set_module(uuid, text, boolean, timestamptz, timestamptz),
            provider.set_suspended(uuid, boolean), provider.set_service(uuid, text, timestamptz, integer, integer),
            provider.add_client(uuid, text, text, timestamptz, integer, integer, timestamptz), provider.activity(text, integer),
            provider.client_visits(uuid), provider.client_invites(uuid), provider.client_owners(uuid), provider.client_modules(uuid),
            provider.plan_list(), provider.client_list(), provider.device_list();
        """;
}
