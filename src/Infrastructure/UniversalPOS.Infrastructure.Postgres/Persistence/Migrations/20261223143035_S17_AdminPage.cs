using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S17_AdminPage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "server_errors",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    place = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    kind = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false),
                    last_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_server_errors", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "stopped_features",
                schema: "platform",
                columns: table => new
                {
                    module = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stopped_features", x => x.module);
                });

            migrationBuilder.CreateIndex(
                name: "ux_server_errors_one_a_day",
                schema: "platform",
                table: "server_errors",
                columns: new[] { "day", "source", "tenant_id", "place", "kind" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            // Both tables are written through functions only. An error is one row a day per client, page and kind, so a page that
            // keeps failing can't fill the disk; rows go after 90 days.
            migrationBuilder.Sql("""
                ALTER TABLE platform.stopped_features ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.stopped_features FORCE ROW LEVEL SECURITY;
                CREATE POLICY everyone_reads ON platform.stopped_features FOR SELECT USING (true);
                ALTER TABLE platform.server_errors ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.server_errors FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON platform.server_errors USING (tenant_id = platform.current_tenant());

                CREATE FUNCTION platform.log_error(p_source text, p_tenant uuid, p_place text, p_kind text) RETURNS void
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ BEGIN
                        INSERT INTO platform.server_errors AS e (id, day, source, tenant_id, place, kind, count, last_at)
                            VALUES (gen_random_uuid(), (now() AT TIME ZONE 'UTC')::date, left(p_source, 10), p_tenant, left(p_place, 120), left(p_kind, 80), 1, now())
                            ON CONFLICT (day, source, tenant_id, place, kind) DO UPDATE SET count = e.count + 1, last_at = now();
                        DELETE FROM platform.server_errors WHERE day < (now() AT TIME ZONE 'UTC')::date - 90;
                    END $$;
                REVOKE ALL ON FUNCTION platform.log_error(text, uuid, text, text) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION platform.log_error(text, uuid, text, text);");

            migrationBuilder.DropTable(
                name: "server_errors",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "stopped_features",
                schema: "platform");
        }
    }
}
