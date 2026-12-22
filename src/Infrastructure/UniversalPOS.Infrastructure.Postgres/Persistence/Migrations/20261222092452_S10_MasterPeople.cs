using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S10_MasterPeople : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Sprint 10 Step 3b: every device seeds its own system roles; the server keeps the first one filed per code and
            // remembers the other devices' ids of the same role here.
            migrationBuilder.Sql("""
                CREATE TABLE sync.master_aliases (
                    tenant_id uuid NOT NULL,
                    kind character varying(32) NOT NULL,
                    alias_id uuid NOT NULL,
                    canonical_id uuid NOT NULL,
                    CONSTRAINT pk_master_aliases PRIMARY KEY (tenant_id, kind, alias_id));
                """);

            // File the customers, suppliers, stores, roles and users already uploaded (in upload order).
            migrationBuilder.Sql("""
                UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL
                WHERE processing_status = 'processed' AND event_type IN (
                    'customers.customer.saved', 'supplier.saved', 'organization.branch.created', 'organization.branch.updated',
                    'identity.role.created', 'identity.role.updated', 'identity.user.created', 'identity.user.updated');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE sync.master_aliases;");
        }
    }
}
