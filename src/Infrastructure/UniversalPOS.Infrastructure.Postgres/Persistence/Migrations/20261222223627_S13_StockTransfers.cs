using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S13_StockTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "transfer_events",
                schema: "sync",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    entry_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transfer_events", x => new { x.tenant_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_transfer_events_tenant_id_seq",
                schema: "sync",
                table: "transfer_events",
                columns: new[] { "tenant_id", "seq" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_transfer_events_tenant_id_transfer_id",
                schema: "sync",
                table: "transfer_events",
                columns: new[] { "tenant_id", "transfer_id" });

            // A business sees its own transfers only. Transfers uploaded to an older server were kept in the inbox: file them now.
            migrationBuilder.Sql("""
                ALTER TABLE sync.transfer_events ENABLE ROW LEVEL SECURITY;
                ALTER TABLE sync.transfer_events FORCE ROW LEVEL SECURITY;
                CREATE POLICY own_account ON sync.transfer_events USING (tenant_id = platform.current_tenant());
                UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL
                WHERE processing_status = 'processed' AND event_type IN ('inventory.transfer.sent', 'inventory.transfer.entry');

                -- Stores added on a device were kept for download only, so no device could be linked to them. Within the plan's
                -- limit they become stores of the account (accounts without a limit, and businesses without an account, get all).
                INSERT INTO organization.branches (id, tenant_id, code, name, address, time_zone, status, created_at, updated_at, row_version)
                SELECT m.id, m.tenant_id, m.payload->>'code', m.payload->>'name', m.payload->>'address', coalesce(m.payload->>'timeZone', 'Asia/Manila'),
                       coalesce(m.payload->>'status', 'Active'), now(), now(), greatest(1, m.row_version)
                FROM sync.master_records m
                WHERE m.kind = 'branch' AND m.payload->>'code' <> '' AND m.payload->>'name' <> ''
                  AND EXISTS (SELECT 1 FROM platform.tenants t WHERE t.id = m.tenant_id)
                  AND NOT EXISTS (SELECT 1 FROM platform.accounts a JOIN platform.plans p ON p.code = a.plan_code
                                  WHERE a.tenant_id = m.tenant_id AND p.max_stores IS NOT NULL)
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transfer_events",
                schema: "sync");
        }
    }
}
