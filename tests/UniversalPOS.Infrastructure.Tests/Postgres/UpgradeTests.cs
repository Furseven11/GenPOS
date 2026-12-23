using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.TestSupport;

namespace UniversalPOS.Infrastructure.Tests.Postgres;

/// <summary>
/// Updates run on a server that already holds accounts. An empty database hides errors: PostgreSQL refused an index of
/// Sprint 16 only when there were accounts to number.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class UpgradeTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Accounts_from_before_sprint_16_get_their_numbers_in_the_order_they_joined()
    {
        var name = "upos_" + Guid.NewGuid().ToString("N");
        await RunAsync(fixture.Database.ConnectionString, $"CREATE DATABASE {name} OWNER tm_migrate");
        var superuser = new NpgsqlConnectionStringBuilder(fixture.Database.ConnectionString) { Database = name }.ConnectionString;
        var migrate = new NpgsqlConnectionStringBuilder(fixture.Database.As("tm_migrate")) { Database = name }.ConnectionString;
        await using var db = new CloudDbContext(CloudTestDatabase.CloudOptions(migrate));
        var before = db.Database.GetMigrations().Last(m => string.CompareOrdinal(m, "20261223085549") < 0);
        await db.GetService<IMigrator>().MigrateAsync(before);
        await RunAsync(superuser, """
            INSERT INTO platform.tenants (id, code, name, status, is_linked_to_cloud, created_at, updated_at, row_version)
                VALUES ('00000000-0000-7000-8000-000000000001', 'A', 'A', 'Active', true, now(), now(), 1);
            INSERT INTO platform.accounts (id, plan_code, status, tenant_id, owner_email, created_at) VALUES
                (gen_random_uuid(), 'TRIAL', 'Active', NULL, 'second@example.com', now()),
                (gen_random_uuid(), 'UNLIMITED', 'Active', '00000000-0000-7000-8000-000000000001', 'first@example.com', now() - interval '1 day');
            """);

        await db.Database.MigrateAsync();

        await RunAsync(superuser, "INSERT INTO platform.accounts (id, plan_code, status, owner_email, created_at) VALUES (gen_random_uuid(), 'TRIAL', 'Active', 'third@example.com', now())");
        await using var all = new CloudDbContext(CloudTestDatabase.CloudOptions(superuser));
        (await all.Accounts.OrderBy(a => a.ClientNumber).Select(a => a.ClientNumber + " " + a.OwnerEmail).ToListAsync())
            .ShouldBe(["1 first@example.com", "2 second@example.com", "3 third@example.com"]);
    }

    private static async Task RunAsync(string connectionString, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
