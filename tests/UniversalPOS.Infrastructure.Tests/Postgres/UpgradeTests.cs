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

    [Fact]
    public async Task Stock_from_before_sprint_20_gets_numbers_details_and_a_balance()
    {
        var name = "upos_" + Guid.NewGuid().ToString("N");
        await RunAsync(fixture.Database.ConnectionString, $"CREATE DATABASE {name} OWNER tm_migrate");
        var superuser = new NpgsqlConnectionStringBuilder(fixture.Database.ConnectionString) { Database = name }.ConnectionString;
        var migrate = new NpgsqlConnectionStringBuilder(fixture.Database.As("tm_migrate")) { Database = name }.ConnectionString;
        await using var db = new CloudDbContext(CloudTestDatabase.CloudOptions(migrate));
        await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_S20_SharedStock", StringComparison.Ordinal)).Last());
        Guid tenant = Id(1), store = Id(2), till1 = Id(3), till2 = Id(4), item = Id(5), user = Id(6), unit = Id(7), delivery = Id(8), sale = Id(9);
        await RunAsync(superuser, $$"""
            INSERT INTO sync.sync_inbox (id, event_id, tenant_id, branch_id, source_device_id, event_type, aggregate_type, aggregate_id, schema_version, payload, occurred_at,
                received_at, processing_status, processed_at) VALUES
              (gen_random_uuid(), gen_random_uuid(), '{{tenant}}', '{{store}}', '{{till1}}', 'inventory.document.posted', 'x', '{{delivery}}', 1,
               '{"id":"{{delivery}}","postedBy":"{{user}}","movements":[{"id":"{{Id(21)}}","unitId":"{{unit}}","quantityEntered":10,"reason":null,"reversalOfId":null},
                 {"id":"{{Id(23)}}","unitId":"{{unit}}","quantityEntered":1.5,"reason":"Damage","reversalOfId":"not an id"}]}', now(), now(), 'processed', now()),
              (gen_random_uuid(), gen_random_uuid(), '{{tenant}}', '{{store}}', '{{till2}}', 'sales.sale.completed', 'x', '{{sale}}', 1,
               '{"id":"{{sale}}","userId":"{{user}}","movements":[{"id":"{{Id(22)}}","unitId":"{{unit}}","quantityEntered":4}]}', now(), now(), 'processed', now()),
              (gen_random_uuid(), gen_random_uuid(), '{{tenant}}', '{{store}}', '{{till1}}', 'catalog.price_breaks.set', 'x', '{{item}}', 1, '{}', now(), now(), 'processed', now()),
              (gen_random_uuid(), gen_random_uuid(), '{{tenant}}', '{{store}}', '{{till1}}', 'sales.sale.completed', 'x', '{{item}}', 1, '{"movements":"none"}', now(), now(), 'processed', now());
            INSERT INTO reporting.stock_movements (id, tenant_id, branch_id, product_id, type, quantity_delta, unit_cost, occurred_at) VALUES
              ('{{Id(23)}}', '{{tenant}}', '{{store}}', '{{item}}', 'AdjustmentOut', -1.5, 30, '2026-12-03Z'),
              ('{{Id(22)}}', '{{tenant}}', '{{store}}', '{{item}}', 'Sale', -4, 0, '2026-12-02Z'),
              ('{{Id(21)}}', '{{tenant}}', '{{store}}', '{{item}}', 'Receipt', 10, 30, '2026-12-01Z'),
              ('{{Id(24)}}', '{{tenant}}', '{{store}}', '{{item}}', 'Receipt', 5.5, 40, '2026-12-04Z');
            INSERT INTO reporting.stock_levels (tenant_id, branch_id, product_id, reorder_level, row_version) VALUES ('{{tenant}}', '{{store}}', '{{item}}', 6, 3);
            """);

        await db.Database.MigrateAsync();

        await using var all = new CloudDbContext(CloudTestDatabase.CloudOptions(superuser));
        var movements = await all.StockMovements.OrderBy(m => m.Seq).ToListAsync();
        movements.Select(m => m.Id).ShouldBe([Id(21), Id(22), Id(23), Id(24)]);
        movements.Take(3).ShouldAllBe(m => m.UserId == user && m.UnitId == unit);
        movements.Select(m => m.DeviceId).ShouldBe([till1, till2, till1, null]);
        movements.Select(m => m.DocumentId).ShouldBe([delivery, sale, delivery, null]);
        (movements[2].Reason, movements[2].ReversalOfId, movements[2].QuantityEntered).ShouldBe(("Damage", null, 1.5m));
        var balance = await all.StockBalances.SingleAsync();
        (balance.OnHand, balance.AverageCost, balance.MovementCount).ShouldBe((10m, 35.5m, 4)); // (4.5 × 30 + 5.5 × 40) / 10
        var level = await all.StockLevels.SingleAsync();
        level.Seq.ShouldBe(5);
        (await all.SyncInbox.CountAsync(i => i.ProcessingStatus == "pending")).ShouldBe(1); // the quantity prices, to be filed

        // What comes next gets a higher number, once.
        for (var i = 0; i < 2; i++)
        {
            await RunAsync(superuser, $"SELECT reporting.file_stock_movement('{Id(25)}', '{tenant}', '{store}', '{item}', 'Sale', -1, 35.5, now(), '{till1}', '{user}', NULL, NULL, NULL, NULL, NULL, NULL)");
        }

        (await all.StockMovements.MaxAsync(m => m.Seq)).ShouldBeGreaterThan(5);
        (await all.StockBalances.AsNoTracking().SingleAsync()).OnHand.ShouldBe(9m);
    }

    /// <summary>Server and devices use the same rule for the average cost, whatever the order.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task The_server_and_a_device_work_out_the_same_average_cost(int seed)
    {
        var random = new Random(seed);
        Guid tenant = Guid.CreateVersion7(), store = Guid.CreateVersion7(), item = Guid.CreateVersion7(), other = Guid.CreateVersion7();
        var balance = new Domain.Inventory.StockBalance(Guid.CreateVersion7(), tenant, store, item, Domain.Catalog.BusinessArea.Store, DateTimeOffset.UtcNow);
        var types = Enum.GetValues<Domain.Inventory.StockMovementType>();
        await using var db = fixture.CreateContext();
        for (var i = 0; i < 300; i++)
        {
            var type = types[random.Next(types.Length)];
            var delta = random.Next(-60_000, 80_000) / 1000m;
            var cost = random.Next(4) == 0 ? 0m : random.Next(1, 900_000) / 10_000m;
            Guid? reverses = random.Next(5) == 0 ? other : null;
            var id = Guid.CreateVersion7();
            if (delta == 0)
            {
                continue;
            }

            balance.ApplyRemote(new Domain.Inventory.StockMovement(id, tenant, store, other, other, item, Domain.Catalog.BusinessArea.Store, type, new(delta), other, new(1m), new(cost), null, null, reverses,
                DateTimeOffset.UtcNow), DateTimeOffset.UtcNow);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT reporting.file_stock_movement({id}, {tenant}, {store}, {item}, {type.ToString()}, {delta}, {cost}, now(), {other}, {other}, {other}, 1, NULL, NULL, {reverses}, 1)");
            var server = await db.StockBalances.AsNoTracking().SingleAsync(b => b.BranchId == store);
            (server.OnHand, server.AverageCost, server.MovementCount).ShouldBe((balance.OnHand.Value, balance.AverageCost.Amount, balance.MovementCount), $"after step {i}");
        }
    }

    private static Guid Id(int n) => Guid.Parse($"00000000-0000-7000-8000-{n:000000000000}");

    private static async Task RunAsync(string connectionString, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
