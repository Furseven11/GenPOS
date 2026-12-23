using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S16_ProviderPortal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence<int>(
                name: "client_numbers",
                schema: "platform");

            migrationBuilder.AddColumn<int>(
                name: "client_number",
                schema: "platform",
                table: "accounts",
                type: "integer",
                nullable: false,
                defaultValueSql: "nextval('platform.client_numbers')");

            migrationBuilder.AddColumn<int>(
                name: "max_devices",
                schema: "platform",
                table: "accounts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_stores",
                schema: "platform",
                table: "accounts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "support_visits",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    requested_by = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    answered_by = table.Column<Guid>(type: "uuid", nullable: true),
                    allowed = table.Column<bool>(type: "boolean", nullable: true),
                    open_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_by = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_support_visits", x => x.id);
                    table.ForeignKey(
                        name: "fk_support_visits_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "platform",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Clients that are already here get their numbers in the order they joined. The sequence already moved past them.
            migrationBuilder.Sql("""
                UPDATE platform.accounts a SET client_number = n.number
                    FROM (SELECT id, row_number() OVER (ORDER BY created_at, id) AS number FROM platform.accounts) n WHERE n.id = a.id;
                -- The account's deferred checks run now: PostgreSQL makes no index while they wait (55006).
                SET CONSTRAINTS ALL IMMEDIATE;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_accounts_client_number",
                schema: "platform",
                table: "accounts",
                column: "client_number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_support_visits_tenant_id_requested_at",
                schema: "platform",
                table: "support_visits",
                columns: new[] { "tenant_id", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ux_support_visits_one_at_a_time",
                schema: "platform",
                table: "support_visits",
                column: "tenant_id",
                unique: true,
                filter: "ended_at IS NULL");

            // Support visits. An owner sees and answers only their own business's requests; nobody writes the table directly.
            // Times are the database's own clock, so no website can stretch a visit.
            migrationBuilder.Sql("""
                ALTER TABLE platform.support_visits ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.support_visits FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON platform.support_visits USING (tenant_id = platform.current_tenant());

                -- True while the owner of the current business allows the provider to look. db-roles.sql puts this on every table
                -- the tm_visit login may read.
                CREATE FUNCTION platform.visit_open() RETURNS boolean
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ SELECT EXISTS (SELECT 1 FROM platform.support_visits WHERE tenant_id = platform.current_tenant()
                              AND allowed AND ended_at IS NULL AND open_until > now()) $$;

                CREATE FUNCTION platform.answer_visit(p_visit uuid, p_user uuid, p_allow boolean) RETURNS boolean
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ BEGIN
                        UPDATE platform.support_visits SET allowed = p_allow, answered_at = now(), answered_by = p_user,
                            open_until = CASE WHEN p_allow THEN now() + interval '1 hour' END,
                            ended_at = CASE WHEN NOT p_allow THEN now() END, ended_by = CASE WHEN NOT p_allow THEN 'owner' END
                        WHERE id = p_visit AND tenant_id = platform.current_tenant() AND answered_at IS NULL AND ended_at IS NULL
                          AND request_ends_at > now();
                        RETURN FOUND;
                    END $$;

                CREATE FUNCTION platform.end_visit(p_visit uuid) RETURNS boolean
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ BEGIN
                        UPDATE platform.support_visits SET ended_at = now(), ended_by = 'owner'
                        WHERE id = p_visit AND tenant_id = platform.current_tenant() AND ended_at IS NULL;
                        RETURN FOUND;
                    END $$;
                REVOKE ALL ON FUNCTION platform.visit_open(), platform.answer_visit(uuid, uuid, boolean), platform.end_visit(uuid) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION platform.end_visit(uuid);
                DROP FUNCTION platform.answer_visit(uuid, uuid, boolean);
                DROP FUNCTION platform.visit_open() CASCADE; -- with the visit rules that db-roles.sql made
                """);

            migrationBuilder.DropTable(
                name: "support_visits",
                schema: "platform");

            migrationBuilder.DropIndex(
                name: "ix_accounts_client_number",
                schema: "platform",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "client_number",
                schema: "platform",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "max_devices",
                schema: "platform",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "max_stores",
                schema: "platform",
                table: "accounts");

            migrationBuilder.DropSequence(
                name: "client_numbers",
                schema: "platform");
        }
    }
}
