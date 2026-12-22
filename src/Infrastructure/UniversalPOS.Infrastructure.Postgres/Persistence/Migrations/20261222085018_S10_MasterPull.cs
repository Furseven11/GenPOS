using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S10_MasterPull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "master_seq",
                schema: "sync");

            migrationBuilder.CreateTable(
                name: "master_conflicts",
                schema: "sync",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_version = table.Column<long>(type: "bigint", nullable: false),
                    server_version = table.Column<long>(type: "bigint", nullable: false),
                    device_payload = table.Column<string>(type: "jsonb", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_master_conflicts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "master_records",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    row_version = table.Column<long>(type: "bigint", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('sync.master_seq')"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    origin = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    origin_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    origin_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_master_records", x => new { x.tenant_id, x.kind, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_master_conflicts_tenant_id_at",
                schema: "sync",
                table: "master_conflicts",
                columns: new[] { "tenant_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_master_records_tenant_id_kind_parent_id",
                schema: "sync",
                table: "master_records",
                columns: new[] { "tenant_id", "kind", "parent_id" });

            migrationBuilder.CreateIndex(
                name: "ix_master_records_tenant_id_seq",
                schema: "sync",
                table: "master_records",
                columns: new[] { "tenant_id", "seq" },
                unique: true);

            // Inbox events already filed in the master store (each is filed once; see CloudInboxProcessing.FileMasterAsync).
            migrationBuilder.Sql("""
                CREATE TABLE sync.master_filed_events (inbox_id uuid PRIMARY KEY, filed_at timestamp with time zone NOT NULL);
                """);

            // File the catalog records the devices already uploaded into the master store (Step 3 pull). Safe to repeat:
            // filing is idempotent.
            migrationBuilder.Sql("""
                UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL
                WHERE processing_status = 'processed' AND event_type IN (
                    'catalog.unit.upserted', 'catalog.category.upserted', 'catalog.brand.upserted', 'catalog.price_list.created',
                    'catalog.product.created', 'catalog.product.updated', 'catalog.price.set');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE sync.master_filed_events;");

            migrationBuilder.DropTable(
                name: "master_conflicts",
                schema: "sync");

            migrationBuilder.DropTable(
                name: "master_records",
                schema: "sync");

            migrationBuilder.DropSequence(
                name: "master_seq",
                schema: "sync");
        }
    }
}
