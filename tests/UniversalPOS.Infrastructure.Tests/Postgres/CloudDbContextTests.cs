using Microsoft.EntityFrameworkCore;
using Npgsql;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Infrastructure.Tests.Postgres;

[Collection(PostgresCollection.Name)]
public sealed class CloudDbContextTests(PostgresFixture fixture)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Migrations_apply_and_create_the_schemas()
    {
        await using var db = fixture.CreateContext();
        (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();

        var schemas = await db.Database
            .SqlQueryRaw<string>("SELECT schema_name AS \"Value\" FROM information_schema.schemata")
            .ToListAsync();
        schemas.ShouldContain("platform");
        schemas.ShouldContain("organization");
        schemas.ShouldContain("identity");
        schemas.ShouldContain("sync");
    }

    [Fact]
    public async Task Tenant_branch_and_device_round_trip()
    {
        var tenant = new Tenant(Guid.CreateVersion7(), "T" + Random.Shared.Next(100000, 999999), "Round Trip", Now);
        var branch = new Branch(Guid.CreateVersion7(), tenant.Id, "MAIN", "Main", null, Now);
        var device = new Device(Guid.CreateVersion7(), branch, "Counter 1", DevicePlatform.Android, "0.1.0", Now);

        await using (var db = fixture.CreateContext())
        {
            db.AddRange(tenant, branch, device);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateContext())
        {
            var loaded = await db.Devices.SingleAsync(d => d.Id == device.Id);
            loaded.TenantId.ShouldBe(tenant.Id);
            loaded.BranchId.ShouldBe(branch.Id);
            loaded.CreatedAt.ShouldBe(Now);
        }
    }

    [Fact]
    public async Task Composite_tenant_key_prevents_pointing_at_another_tenants_branch()
    {
        var tenantA = new Tenant(Guid.CreateVersion7(), "A" + Random.Shared.Next(100000, 999999), "A", Now);
        var tenantB = new Tenant(Guid.CreateVersion7(), "B" + Random.Shared.Next(100000, 999999), "B", Now);
        var branchA = new Branch(Guid.CreateVersion7(), tenantA.Id, "MAIN", "Main A", null, Now);
        await using (var db = fixture.CreateContext())
        {
            db.AddRange(tenantA, tenantB, branchA);
            await db.SaveChangesAsync();
        }

        // Bypass the domain (which already forbids this) to prove the database also refuses it.
        await using var raw = fixture.CreateContext();
        var ex = await Should.ThrowAsync<PostgresException>(() => raw.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO identity.devices (id, tenant_id, branch_id, device_name, platform, app_version, last_seen_at, created_at, updated_at, row_version)
            VALUES ({Guid.CreateVersion7()}, {tenantB.Id}, {branchA.Id}, 'rogue', 'Android', '0.1.0', {Now}, {Now}, {Now}, 1)
            """));
        ex.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
    }
}
