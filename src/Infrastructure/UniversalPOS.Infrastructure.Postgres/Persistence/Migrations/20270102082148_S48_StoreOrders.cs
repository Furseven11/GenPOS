using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S48_StoreOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "order_branches",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    listed = table.Column<bool>(type: "boolean", nullable: false),
                    counter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    opens_at = table.Column<int>(type: "integer", nullable: false),
                    closes_at = table.Column<int>(type: "integer", nullable: false),
                    hold_minutes = table.Column<int>(type: "integer", nullable: false),
                    answer_minutes = table.Column<int>(type: "integer", nullable: false),
                    max_waiting = table.Column<int>(type: "integer", nullable: false),
                    phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    email = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    row_version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_order_branches", x => new { x.tenant_id, x.branch_id });
                });

            migrationBuilder.CreateTable(
                name: "order_holds",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    area = table.Column<int>(type: "integer", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_order_holds", x => new { x.tenant_id, x.branch_id, x.device_id, x.order_id, x.product_id, x.area });
                });

            migrationBuilder.CreateTable(
                name: "order_links",
                schema: "sync",
                columns: table => new
                {
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    poster_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_order_links", x => x.hash);
                });

            migrationBuilder.CreateTable(
                name: "order_posters",
                schema: "sync",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    code = table.Column<string>(type: "character varying(22)", maxLength: 22, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_order_posters", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_order_links_tenant_id_poster_id_created_at",
                schema: "sync",
                table: "order_links",
                columns: new[] { "tenant_id", "poster_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_order_posters_code",
                schema: "sync",
                table: "order_posters",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_order_posters_tenant_id_branch_id",
                schema: "sync",
                table: "order_posters",
                columns: new[] { "tenant_id", "branch_id" });

            // Own business only, like every other table. The two searches by a secret run before the business is known (docs/SPRINT-48.md): one row, no lists.
            migrationBuilder.Sql("""
                DO $$
                DECLARE t text;
                BEGIN
                    FOREACH t IN ARRAY ARRAY['order_branches', 'order_posters', 'order_links', 'order_holds'] LOOP
                        EXECUTE format('ALTER TABLE sync.%I ENABLE ROW LEVEL SECURITY', t);
                        EXECUTE format('ALTER TABLE sync.%I FORCE ROW LEVEL SECURITY', t);
                        EXECUTE format('CREATE POLICY own_account ON sync.%I USING (tenant_id = platform.current_tenant())', t);
                    END LOOP;
                END $$;

                CREATE FUNCTION sync.find_order_poster(p_code text)
                    RETURNS TABLE (id uuid, tenant_id uuid, branch_id uuid, name text, enabled boolean)
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ SELECT p.id, p.tenant_id, p.branch_id, p.name::text, p.enabled FROM sync.order_posters p WHERE p.code = p_code $$;

                CREATE FUNCTION sync.find_order_link(p_hash text, p_now timestamptz)
                    RETURNS TABLE (tenant_id uuid, device_id uuid)
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog
                    AS $$ SELECT l.tenant_id, l.device_id FROM sync.order_links l WHERE l.hash = p_hash AND l.expires_at > p_now $$;
                REVOKE ALL ON FUNCTION sync.find_order_poster(text), sync.find_order_link(text, timestamptz) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS sync.find_order_poster(text); DROP FUNCTION IF EXISTS sync.find_order_link(text, timestamptz);");

            migrationBuilder.DropTable(
                name: "order_branches",
                schema: "sync");

            migrationBuilder.DropTable(
                name: "order_holds",
                schema: "sync");

            migrationBuilder.DropTable(
                name: "order_links",
                schema: "sync");

            migrationBuilder.DropTable(
                name: "order_posters",
                schema: "sync");
        }
    }
}
