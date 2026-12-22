using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S11_PlansAndAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "account_id",
                schema: "identity",
                table: "activation_codes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "plans",
                schema: "platform",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    max_stores = table.Column<int>(type: "integer", nullable: true),
                    max_devices = table.Column<int>(type: "integer", nullable: true),
                    features = table.Column<string[]>(type: "text[]", nullable: false),
                    duration_days = table.Column<int>(type: "integer", nullable: true),
                    grace_days = table.Column<int>(type: "integer", nullable: false),
                    is_trial = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plans", x => x.code);
                });

            migrationBuilder.CreateTable(
                name: "accounts",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    owner_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_notice_for = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accounts", x => x.id);
                    table.ForeignKey(
                        name: "fk_accounts_plans_plan_code",
                        column: x => x.plan_code,
                        principalSchema: "platform",
                        principalTable: "plans",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trial_devices",
                schema: "platform",
                columns: table => new
                {
                    hardware_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trial_devices", x => x.hardware_hash);
                    table.ForeignKey(
                        name: "fk_trial_devices_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "platform",
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_accounts_owner_email",
                schema: "platform",
                table: "accounts",
                column: "owner_email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_accounts_plan_code",
                schema: "platform",
                table: "accounts",
                column: "plan_code");

            migrationBuilder.CreateIndex(
                name: "ix_accounts_tenant_id",
                schema: "platform",
                table: "accounts",
                column: "tenant_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_trial_devices_account_id",
                schema: "platform",
                table: "trial_devices",
                column: "account_id");

            migrationBuilder.Sql("""
                -- Starting settings (docs/SPRINT-11.md §4); the server owner changes them with the admin commands.
                INSERT INTO platform.plans (code, name, max_stores, max_devices, features, duration_days, grace_days, is_trial) VALUES
                    ('UNLIMITED', 'Unlimited', NULL, NULL, '{*}', NULL, 0, false),
                    ('PAID', 'Paid', NULL, NULL, '{*}', NULL, 7, false),
                    ('TRIAL', 'Free trial', 1, 1, '{}', 30, 7, true);

                -- Businesses from before plans existed, and link codes still waiting to be used, stay unlimited.
                INSERT INTO platform.accounts (id, plan_code, status, tenant_id, created_at, started_at)
                    SELECT gen_random_uuid(), 'UNLIMITED', 'Active', id, created_at, created_at FROM platform.tenants;
                UPDATE identity.activation_codes SET account_id = gen_random_uuid() WHERE kind = 'LinkBusiness' AND used_at IS NULL;
                INSERT INTO platform.accounts (id, plan_code, status, created_at)
                    SELECT account_id, 'UNLIMITED', 'Active', created_at FROM identity.activation_codes WHERE account_id IS NOT NULL;

                -- Checked at the end of the transaction: an enrolment joins the account and the new business in one.
                ALTER TABLE platform.accounts ADD CONSTRAINT fk_accounts_tenants_tenant_id FOREIGN KEY (tenant_id)
                    REFERENCES platform.tenants (id) DEFERRABLE INITIALLY DEFERRED;

                CREATE FUNCTION platform.current_account() RETURNS uuid LANGUAGE sql STABLE
                    AS $$ SELECT NULLIF(current_setting('tm.account_id', true), '')::uuid $$;

                -- The API and portal logins may read their own account. Plans, end dates and status change only through
                -- start_account or the support login.
                ALTER TABLE platform.accounts ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.accounts FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON platform.accounts
                    USING (tenant_id = platform.current_tenant() OR id = platform.current_account());
                ALTER TABLE platform.trial_devices ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.trial_devices FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON platform.trial_devices USING (false);
                DROP POLICY own_account ON identity.activation_codes;
                CREATE POLICY own_account ON identity.activation_codes USING (tenant_id = platform.current_tenant()
                    OR account_id = platform.current_account() OR code_hash = NULLIF(current_setting('tm.code_hash', true), ''));

                CREATE FUNCTION platform.start_account(p_account uuid, p_tenant uuid, p_hardware text, p_now timestamptz) RETURNS text
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$
                    DECLARE a platform.accounts; p platform.plans;
                    BEGIN
                        SELECT * INTO a FROM platform.accounts WHERE id = p_account FOR UPDATE;
                        IF NOT FOUND THEN RETURN 'not_found'; END IF;
                        IF a.status <> 'Active' THEN RETURN 'suspended'; END IF;
                        IF a.tenant_id IS NOT NULL THEN RETURN 'used'; END IF;
                        SELECT * INTO p FROM platform.plans WHERE code = a.plan_code;
                        IF p.is_trial THEN
                            IF p_hardware IS NULL OR length(p_hardware) <> 64 THEN RETURN 'device_unknown'; END IF;
                            INSERT INTO platform.trial_devices (hardware_hash, account_id, started_at) VALUES (p_hardware, p_account, p_now)
                                ON CONFLICT DO NOTHING;
                            IF NOT FOUND THEN RETURN 'device_had_trial'; END IF;
                        END IF;
                        UPDATE platform.accounts SET tenant_id = p_tenant, started_at = p_now,
                            ends_at = COALESCE(a.ends_at, p_now + make_interval(days => p.duration_days)) WHERE id = p_account;
                        RETURN 'started';
                    END $$;
                REVOKE ALL ON FUNCTION platform.start_account(uuid, uuid, text, timestamptz) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION platform.start_account(uuid, uuid, text, timestamptz);
                DROP POLICY own_account ON identity.activation_codes;
                CREATE POLICY own_account ON identity.activation_codes USING (tenant_id = platform.current_tenant()
                    OR code_hash = NULLIF(current_setting('tm.code_hash', true), ''));
                DROP POLICY own_account ON platform.accounts;
                DROP FUNCTION platform.current_account();
                """);

            migrationBuilder.DropTable(
                name: "trial_devices",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "accounts",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "plans",
                schema: "platform");

            migrationBuilder.DropColumn(
                name: "account_id",
                schema: "identity",
                table: "activation_codes");
        }
    }
}
