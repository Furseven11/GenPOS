using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Portal.Migrations
{
    /// <inheritdoc />
    public partial class S11_PortalSeparation : Migration
    {
        // Sprint 11 Step 1. Sign-in has to find an owner by email before the account is known, so the portal's sign-in store
        // (PortalIdentityDbContext only) sets tm.identity = 'on'. Business queries never set it and see their own account's
        // owners only; the API login has no rights in this schema at all.
        private const string OwnUser = "tenant_id = platform.current_tenant() OR current_setting('tm.identity', true) = 'on'";

        private static readonly string[] UserChildren = ["AspNetUserClaims", "AspNetUserLogins", "AspNetUserRoles", "AspNetUserTokens"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Protect("AspNetUsers", OwnUser));
            foreach (var table in UserChildren)
            {
                migrationBuilder.Sql(Protect(table, "EXISTS (SELECT 1 FROM portal.\"AspNetUsers\" u WHERE u.id = user_id)"));
            }

            // The audit log is one hash chain over all accounts: an owner reads only their own lines, and lines are added only
            // through append_audit, which holds the chain lock and checks the previous hash.
            migrationBuilder.Sql("""
                ALTER TABLE portal.audit_log ENABLE ROW LEVEL SECURITY;
                ALTER TABLE portal.audit_log FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON portal.audit_log FOR SELECT USING (tenant_id = platform.current_tenant());

                CREATE FUNCTION portal.lock_audit() RETURNS text
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ BEGIN
                        PERFORM pg_advisory_xact_lock(92828477649524);
                        RETURN (SELECT hash FROM portal.audit_log ORDER BY id DESC LIMIT 1);
                    END $$;

                CREATE FUNCTION portal.append_audit(p_tenant uuid, p_user uuid, p_action text, p_detail text, p_at timestamptz, p_prev text, p_hash text)
                    RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ BEGIN
                        IF p_prev IS DISTINCT FROM coalesce(portal.lock_audit(), repeat('0', 64)) THEN
                            RAISE EXCEPTION 'The audit chain moved on; read the last hash again.';
                        END IF;
                        INSERT INTO portal.audit_log (tenant_id, user_id, action, detail, at, prev_hash, hash)
                        VALUES (p_tenant, p_user, p_action, p_detail, p_at, p_prev, p_hash);
                    END $$;

                REVOKE ALL ON FUNCTION portal.lock_audit(), portal.append_audit(uuid, uuid, text, text, timestamptz, text, text) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION portal.append_audit(uuid, uuid, text, text, timestamptz, text, text);
                DROP FUNCTION portal.lock_audit();
                """);
            foreach (var table in UserChildren.Append("AspNetUsers").Append("audit_log"))
            {
                migrationBuilder.Sql($"""
                    DROP POLICY own_account ON portal."{table}";
                    ALTER TABLE portal."{table}" NO FORCE ROW LEVEL SECURITY;
                    ALTER TABLE portal."{table}" DISABLE ROW LEVEL SECURITY;
                    """);
            }
        }

        private static string Protect(string table, string rule) => $"""
            ALTER TABLE portal."{table}" ENABLE ROW LEVEL SECURITY;
            ALTER TABLE portal."{table}" FORCE ROW LEVEL SECURITY;
            CREATE POLICY own_account ON portal."{table}" USING ({rule}) WITH CHECK ({rule});
            """;
    }
}
