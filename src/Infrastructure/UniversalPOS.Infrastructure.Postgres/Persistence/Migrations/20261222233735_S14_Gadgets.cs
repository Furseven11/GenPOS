using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S14_Gadgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sale_salespeople",
                schema: "reporting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    cost = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_salespeople", x => new { x.tenant_id, x.sale_id, x.user_id });
                });

            migrationBuilder.CreateTable(
                name: "serial_entries",
                schema: "reporting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    serial2 = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_serial_entries", x => new { x.tenant_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "store_events",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shared = table.Column<bool>(type: "boolean", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_store_events", x => new { x.tenant_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_sale_salespeople_tenant_id_occurred_at",
                schema: "reporting",
                table: "sale_salespeople",
                columns: new[] { "tenant_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_serial_entries_tenant_id_serial",
                schema: "reporting",
                table: "serial_entries",
                columns: new[] { "tenant_id", "serial" });

            migrationBuilder.CreateIndex(
                name: "ix_serial_entries_tenant_id_serial2",
                schema: "reporting",
                table: "serial_entries",
                columns: new[] { "tenant_id", "serial2" },
                filter: "serial2 IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_store_events_tenant_id_kind_aggregate_id",
                schema: "sync",
                table: "store_events",
                columns: new[] { "tenant_id", "kind", "aggregate_id" });

            migrationBuilder.CreateIndex(
                name: "ix_store_events_tenant_id_seq",
                schema: "sync",
                table: "store_events",
                columns: new[] { "tenant_id", "seq" },
                unique: true);

            // A business sees its own rows only. What a newer app uploaded to an older server was kept in the inbox: file it now.
            migrationBuilder.Sql("""
                ALTER TABLE sync.store_events ENABLE ROW LEVEL SECURITY;
                ALTER TABLE sync.store_events FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON sync.store_events USING (tenant_id = platform.current_tenant());
                ALTER TABLE reporting.serial_entries ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.serial_entries FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.serial_entries USING (tenant_id = platform.current_tenant());
                ALTER TABLE reporting.sale_salespeople ENABLE ROW LEVEL SECURITY;
                ALTER TABLE reporting.sale_salespeople FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON reporting.sale_salespeople USING (tenant_id = platform.current_tenant());
                UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL
                WHERE processing_status = 'processed' AND event_type LIKE 'gadgets.%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sale_salespeople",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "serial_entries",
                schema: "reporting");

            migrationBuilder.DropTable(
                name: "store_events",
                schema: "sync");
        }
    }
}
