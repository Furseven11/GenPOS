using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S10_TerminalRestore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Sprint 10 Step 3c: each device's newest numbering and totals snapshot, and which counter continues which.
            migrationBuilder.Sql("""
                CREATE TABLE sync.terminal_states (
                    device_id uuid NOT NULL CONSTRAINT pk_terminal_states PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    branch_id uuid NOT NULL,
                    snapshot_no bigint NOT NULL,
                    state jsonb NOT NULL,
                    received_at timestamp with time zone NOT NULL);
                CREATE INDEX ix_terminal_states_tenant_branch ON sync.terminal_states (tenant_id, branch_id);
                CREATE TABLE sync.counter_continuations (
                    from_device_id uuid NOT NULL CONSTRAINT pk_counter_continuations PRIMARY KEY,
                    to_device_id uuid NOT NULL CONSTRAINT ux_counter_continuations_to UNIQUE,
                    tenant_id uuid NOT NULL,
                    at timestamp with time zone NOT NULL);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE sync.counter_continuations; DROP TABLE sync.terminal_states;");
        }
    }
}
