using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Tests.Postgres;

/// <summary>
/// Sprint 11 Step 1: account B can't read, count, change or add account A's rows, in any table, as the API's or the portal's
/// own database login. The table list comes from the database, so a new table without protection fails here.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AccountSeparationTests(PostgresFixture fixture)
{
    /// <summary>Tables that hold no account's data. Adding one here is a decision, not a formality.</summary>
    private static readonly string[] SharedTables =
    [
        "platform.__ef_migrations_history", "portal.__ef_migrations_history", "portal.AspNetRoles", "portal.AspNetRoleClaims",
        "platform.plans", "provider.__ef_migrations_history",
    ];

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Every_table_with_account_data_has_forced_row_level_security_and_a_policy()
    {
        var open = await RowsAsync(fixture.Database.ConnectionString, null, """
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%'
              AND NOT (c.relrowsecurity AND c.relforcerowsecurity AND EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid))
            """);
        open.Order().ShouldBe(SharedTables.Order());
    }

    [Theory]
    [InlineData("tm_api")]
    [InlineData("tm_portal")]
    public async Task Another_account_sees_and_changes_nothing_in_any_table(string role)
    {
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var tables = await FillEveryTableAsync(a);
        tables.Count.ShouldBeGreaterThan(30);

        foreach (var (table, column) in tables)
        {
            if ((await RowsAsync(fixture.Database.ConnectionString, null, $"SELECT has_table_privilege('{role}', '{table}', 'SELECT')::text"))[0] == "false")
            {
                // Nobody reads which devices had a trial or what the provider wrote down, and the API can't open the portal's tables
                // or the support visits at all.
                (table is "platform.trial_devices" or "platform.server_errors" || table.StartsWith("provider.", StringComparison.Ordinal) || (role == "tm_api" && table == "platform.support_visits") || (role == "tm_api" && table.StartsWith("portal.", StringComparison.Ordinal))).ShouldBeTrue(table);
                continue;
            }

            if (table == "platform.stopped_features")
            {
                continue; // which features are off is the same for everyone and belongs to no account; ProviderSeparationTests checks who writes it
            }

            if (table is "portal.sign_ups" or "portal.sign_up_mails" or "portal.owner_invites")
            {
                // No account yet, so nobody's business query sees them; only the sign-in store does (tm.identity).
                (await RowsAsync(fixture.Database.As(role), a, $"SELECT count(*)::text FROM {table}")).ShouldBe(["0"], table);
                continue;
            }

            (await RowsAsync(fixture.Database.As(role), a, $"SELECT count(*)::text FROM {table}")).ShouldNotBe(["0"], $"{table}: its own account");
            (await RowsAsync(fixture.Database.As(role), b, $"SELECT count(*)::text FROM {table}")).ShouldBe(["0"], $"{table}: another account");
            (await RowsAsync(fixture.Database.As(role), null, $"SELECT count(*)::text FROM {table}")).ShouldBe(["0"], $"{table}: no account set");

            if ((await RowsAsync(fixture.Database.ConnectionString, null, $"SELECT has_table_privilege('{role}', '{table}', 'UPDATE')::text"))[0] == "true")
            {
                (await RowsAsync(fixture.Database.As(role), b, $"WITH u AS (UPDATE {table} SET {column} = {column} RETURNING 1) SELECT count(*)::text FROM u"))
                    .ShouldBe(["0"], $"{table}: change");
            }
        }
    }

    [Fact]
    public async Task A_row_can_not_be_added_to_or_moved_into_another_account()
    {
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await FillEveryTableAsync(a);
        await FillEveryTableAsync(b);
        var api = fixture.Database.As("tm_api");

        (await Should.ThrowAsync<PostgresException>(() => RowsAsync(api, b,
            $"INSERT INTO reporting.units (id, tenant_id, code, name, row_version) VALUES (gen_random_uuid(), '{a}', 'X', 'X', 1)")))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await Should.ThrowAsync<PostgresException>(() => RowsAsync(api, b, $"UPDATE reporting.units SET tenant_id = '{a}'")))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Theory]
    [InlineData("tm_api")]
    [InlineData("tm_portal")]
    public async Task The_app_logins_can_not_switch_the_protection_off(string role)
    {
        var login = fixture.Database.As(role);
        foreach (var sql in new[]
        {
            "ALTER TABLE reporting.sales DISABLE ROW LEVEL SECURITY", "DROP POLICY own_account ON reporting.sales", "SET ROLE tm_migrate",
            "SET ROLE tm_support", "UPDATE platform.accounts SET ends_at = NULL", "UPDATE platform.plans SET max_devices = NULL", "DELETE FROM reporting.sales", "CREATE TABLE platform.x (id int)",
        })
        {
            (await Should.ThrowAsync<PostgresException>(() => RowsAsync(login, null, sql))).SqlState
                .ShouldBe(PostgresErrorCodes.InsufficientPrivilege, sql);
        }

        (await Should.ThrowAsync<PostgresException>(() => RowsAsync(login, null, "SET row_security = off; SELECT count(*)::text FROM reporting.sales")))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task A_pooled_connection_never_carries_the_account_into_the_next_request()
    {
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await FillEveryTableAsync(a);
        await FillEveryTableAsync(b);
        // One connection for everyone, and no reset by the driver: only TenantSession stands between two requests.
        var oneConnection = new NpgsqlConnectionStringBuilder(fixture.Database.As("tm_api")) { MaxPoolSize = 1, NoResetOnClose = true }.ConnectionString;
        await using var services = new ServiceCollection().AddUniversalPosPostgres(oneConnection).BuildServiceProvider();

        async Task<List<Guid>> SeenAsync(Guid? tenant)
        {
            await using var scope = services.CreateAsyncScope();
            if (tenant is { } t)
            {
                scope.ServiceProvider.GetRequiredService<ITenantScope>().Enter(t);
            }

            return await scope.ServiceProvider.GetRequiredService<CloudDbContext>().Tenants.Select(x => x.Id).ToListAsync();
        }

        (await SeenAsync(a)).ShouldBe([a]);
        (await SeenAsync(b)).ShouldBe([b]);
        (await SeenAsync(null)).ShouldBeEmpty();
        (await SeenAsync(a)).ShouldBe([a]);
    }

    [Fact]
    public async Task The_account_stays_right_after_a_rollback_inside_one_request()
    {
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await FillEveryTableAsync(a);
        await FillEveryTableAsync(b);
        await using var services = new ServiceCollection().AddUniversalPosPostgres(fixture.Database.As("tm_api")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantScope>();
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
        await db.Database.OpenConnectionAsync();
        tenant.Enter(a);
        (await db.Tenants.Select(x => x.Id).ToListAsync()).ShouldBe([a]);

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            tenant.Enter(b);
            (await db.Tenants.Select(x => x.Id).ToListAsync()).ShouldBe([b]);
            await tx.RollbackAsync(); // PostgreSQL puts account A back here
        }

        (await db.Tenants.Select(x => x.Id).ToListAsync()).ShouldBe([b]);
    }

    /// <summary>
    /// Puts one row of the account in every protected table (constraints off, values made up by type) and returns the tables
    /// with a column to update.
    /// </summary>
    private async Task<List<(string Table, string Column)>> FillEveryTableAsync(Guid tenant)
    {
        await using var conn = new NpgsqlConnection(fixture.Database.ConnectionString);
        await conn.OpenAsync();
        await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", conn))
        {
            await replica.ExecuteNonQueryAsync(); // no foreign keys while filling
        }

        var columns = new List<(string Table, string Column, string Type, int Length, bool Needed)>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT format('%I.%I', n.nspname, c.relname), a.attname, format_type(a.atttypid, NULL),
                CASE WHEN a.atttypmod > 4 THEN a.atttypmod - 4 ELSE 64 END, a.attnotnull AND a.attidentity = '' AND NOT a.atthasdef
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
            WHERE c.relkind = 'r' AND c.relrowsecurity ORDER BY 1, a.attnum
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                columns.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)));
            }
        }

        // Parents and children share this id, so "belongs to its parent's account" can be followed.
        var row = Guid.CreateVersion7();
        var tables = columns.GroupBy(c => c.Table).ToList();
        foreach (var table in tables)
        {
            var used = table.Where(c => c.Needed || c.Column == "tenant_id").ToList();
            var values = used.Select(c => c switch
            {
                { Column: "tenant_id" } => $"'{tenant}'",
                { Column: "id", Table: "platform.tenants" } => $"'{tenant}'",
                { Type: "uuid" } => $"'{row}'",
                { Type: "boolean" } => "false",
                { Type: "jsonb" } => "'{}'",
                { Type: "text[]" } => "'{}'",
                { Type: "date" } => "'2026-12-22'",
                { Type: "timestamp with time zone" } => $"'{Now:O}'",
                { Type: "integer" or "bigint" or "smallint" or "numeric" } => "1",
                _ => $"right('{row:N}', {c.Length})",
            });
            await using var insert = new NpgsqlCommand(
                $"INSERT INTO {table.Key} ({string.Join(", ", used.Select(c => $"\"{c.Column}\""))}) VALUES ({string.Join(", ", values)})", conn);
            await insert.ExecuteNonQueryAsync();
        }

        return tables.Select(t => (t.Key, t.First(c => c.Needed).Column)).ToList();
    }

    private static async Task<List<string>> RowsAsync(string connectionString, Guid? tenant, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        if (tenant is { } t)
        {
            await using var set = new NpgsqlCommand($"SELECT set_config('tm.tenant_id', '{t}', false)", conn);
            await set.ExecuteNonQueryAsync();
        }

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await r.ReadAsync())
        {
            rows.Add(r.GetString(0));
        }

        return rows;
    }
}
