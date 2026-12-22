using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S11_SignUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The portal login can't write accounts. It may open a trial for an email address that has none, and take the list of
            // accounts whose end date is near, each end date once.
            migrationBuilder.Sql("""
                CREATE FUNCTION platform.open_trial(p_account uuid, p_email text, p_now timestamptz) RETURNS boolean
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ BEGIN
                        INSERT INTO platform.accounts (id, plan_code, status, owner_email, created_at)
                            VALUES (p_account, 'TRIAL', 'Active', lower(p_email), p_now) ON CONFLICT (owner_email) DO NOTHING;
                        RETURN FOUND;
                    END $$;

                CREATE FUNCTION platform.take_end_notices(p_now timestamptz, p_days integer)
                    RETURNS TABLE (owner_email text, business text, plan text, ends_at timestamptz)
                    LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$
                        UPDATE platform.accounts a SET end_notice_for = a.ends_at FROM platform.plans p
                        WHERE p.code = a.plan_code AND a.status = 'Active' AND a.ends_at <= p_now + make_interval(days => p_days)
                          AND a.end_notice_for IS DISTINCT FROM a.ends_at
                        RETURNING a.owner_email::text, (SELECT t.code || ' ' || t.name FROM platform.tenants t WHERE t.id = a.tenant_id),
                            p.name::text, a.ends_at;
                    $$;
                REVOKE ALL ON FUNCTION platform.open_trial(uuid, text, timestamptz), platform.take_end_notices(timestamptz, integer) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION platform.take_end_notices(timestamptz, integer);
                DROP FUNCTION platform.open_trial(uuid, text, timestamptz);
                """);
        }
    }
}
