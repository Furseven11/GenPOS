using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Organization;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

public sealed class LocalDatabaseTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;

    public async Task InitializeAsync() => _db = await LocalDatabase.CreateAsync();

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    [Fact]
    public async Task Create_local_business_writes_business_rows_and_outbox_rows_together()
    {
        var result = await _db.CreateBusinessAsync();

        var (tenants, branches, devices, outbox, settings) = await _db.WithDbAsync(async db => (
            await db.Tenants.CountAsync(),
            await db.Branches.CountAsync(),
            await db.Devices.CountAsync(),
            await db.SyncOutbox.OrderBy(o => o.OccurredAt).ToListAsync(),
            await db.AppSettings.CountAsync()));

        tenants.ShouldBe(1);
        branches.ShouldBe(1);
        devices.ShouldBe(1);
        settings.ShouldBe(4); // + catalog.builtin_lists_version
        outbox.Count.ShouldBe(LocalDatabase.NewBusinessOutboxCount); // tenant, profile, branch, device, roles, owner, catalog seed rows, built-in lists
        outbox.ShouldAllBe(o => o.SyncStatus == OutboxStatus.Pending);
        outbox.ShouldContain(o => o.EventType == SyncEventTypes.TenantCreated && o.AggregateId == result.TenantId);
        outbox.Select(o => o.EventId).Distinct().Count().ShouldBe(LocalDatabase.NewBusinessOutboxCount);
    }

    [Fact]
    public async Task Current_business_summary_shows_pending_outbox_count()
    {
        await _db.CreateBusinessAsync();
        await using var scope = _db.Services.CreateAsyncScope();
        var summary = await scope.ServiceProvider.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync();

        summary.ShouldNotBeNull();
        summary.BusinessName.ShouldBe("Acme Mart");
        summary.BranchName.ShouldBe("Main Store");
        summary.PendingOutboxCount.ShouldBe(LocalDatabase.NewBusinessOutboxCount);
    }

    [Fact]
    public async Task Data_survives_reopening_the_database_with_the_same_key()
    {
        await _db.CreateBusinessAsync();
        var dir = _db.Directory;
        var keys = _db.Keys;
        await _db.DisposeAsync();

        await using var reopened = await LocalDatabase.CreateAsync(dir, keys);
        (await reopened.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(LocalDatabase.NewBusinessOutboxCount);
        (await reopened.WithDbAsync(db => db.Tenants.Select(t => t.Name).SingleAsync())).ShouldBe("Acme Mart");

        _db = reopened; // disposed again by DisposeAsync; harmless
    }

    [Fact]
    public async Task Database_file_is_encrypted_and_unreadable_without_the_key()
    {
        await _db.CreateBusinessAsync();
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);"));
        SqliteConnection.ClearAllPools();

        var copy = Path.Combine(_db.Directory, "stolen-copy.db");
        File.Copy(_db.DatabasePath, copy);

        // No plaintext SQLite header and no plaintext business data in the file.
        var bytes = await File.ReadAllBytesAsync(copy);
        System.Text.Encoding.ASCII.GetString(bytes, 0, 15).ShouldNotBe("SQLite format 3");
        System.Text.Encoding.UTF8.GetString(bytes).ShouldNotContain("Acme Mart");

        OpenAndCount(copy, password: null).ShouldBeNull();
        OpenAndCount(copy, password: "not-the-key").ShouldBeNull();
        OpenAndCount(copy, LocalConnectionStringProvider.RawKey(new string('a', 64))).ShouldBeNull();

        var realKey = await _db.Keys.GetAsync(LocalDatabaseKeyProvider.KeyName);
        OpenAndCount(copy, LocalConnectionStringProvider.RawKey(realKey!)).ShouldBe(1);
        OpenAndCount(copy, realKey).ShouldBeNull(); // the hex text as a passphrase is not the key either
    }

    [Fact]
    public async Task Existing_database_with_missing_key_is_refused_and_left_untouched()
    {
        await _db.CreateBusinessAsync();
        var dir = _db.Directory;
        await _db.DisposeAsync();
        var before = await File.ReadAllBytesAsync(Path.Combine(dir, "universalpos.db"));

        await Should.ThrowAsync<LocalDatabaseKeyMissingException>(() =>
            LocalDatabase.CreateAsync(dir, new InMemoryLocalKeyStore()));

        (await File.ReadAllBytesAsync(Path.Combine(dir, "universalpos.db"))).ShouldBe(before);
        _db = await LocalDatabase.CreateAsync(dir, _db.Keys);
    }

    [Fact]
    public async Task Foreign_keys_and_wal_are_enabled_on_connections()
    {
        var (fk, journal) = await _db.WithDbAsync(async db =>
        {
            await db.Database.OpenConnectionAsync();
            var f = await db.Database.SqlQueryRaw<long>("PRAGMA foreign_keys").ToListAsync();
            var j = await db.Database.SqlQueryRaw<string>("PRAGMA journal_mode").ToListAsync();
            return (f.Single(), j.Single());
        });
        fk.ShouldBe(1L);
        journal.ShouldBe("wal");
    }

    private static long? OpenAndCount(string path, string? password)
    {
        try
        {
            using var conn = new SqliteConnection(LocalConnectionStringProvider.Build(path, password) + ";Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM tenants";
            return (long)cmd.ExecuteScalar()!;
        }
        catch (SqliteException)
        {
            return null;
        }
    }
}

public sealed class LocalDatabaseAtomicityTests
{
    private sealed class FailingOutboxWriter(IOutboxWriter inner) : IOutboxWriter
    {
        public Task<Guid> EnqueueAsync<TPayload>(string eventType, string aggregateType, Guid aggregateId, TPayload payload,
            CancellationToken cancellationToken = default) =>
            eventType == SyncEventTypes.DeviceRegistered
                ? throw new InvalidOperationException("Simulated crash while writing the outbox")
                : inner.EnqueueAsync(eventType, aggregateType, aggregateId, payload, cancellationToken);
    }

    private sealed class FailingSaveInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated disk failure during SaveChanges");
    }

    [Fact]
    public async Task Failure_while_writing_outbox_writes_neither_business_nor_outbox_rows()
    {
        await using var db = await LocalDatabase.CreateAsync(configure: services =>
        {
            var original = services.Single(d => d.ServiceType == typeof(IOutboxWriter));
            services.Remove(original);
            services.AddScoped(original.ImplementationType!);
            services.AddScoped<IOutboxWriter>(sp => new FailingOutboxWriter((IOutboxWriter)sp.GetRequiredService(original.ImplementationType!)));
        });

        await Should.ThrowAsync<InvalidOperationException>(db.CreateBusinessAsync);

        await AssertEmpty(db);
        LocalDatabase.DeleteDirectory(db.Directory);
    }

    [Fact]
    public async Task Failure_during_save_writes_neither_business_nor_outbox_rows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "upos-tests", Guid.NewGuid().ToString("N"));
        await using (var setup = await LocalDatabase.CreateAsync(dir))
        {
            var keys = setup.Keys;
            await setup.DisposeAsync();

            var options = new DbContextOptionsBuilder<LocalDbContext>()
                .UseSqlite(LocalConnectionStringProvider.Build(setup.DatabasePath,
                    LocalConnectionStringProvider.RawKey((await keys.GetAsync(LocalDatabaseKeyProvider.KeyName))!)))
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(new FailingSaveInterceptor())
                .Options;

            await using var failing = await LocalDatabase.CreateAsync(dir, keys, services =>
            {
                services.AddScoped(_ => new LocalDbContext(options));
            });

            await Should.ThrowAsync<IOException>(failing.CreateBusinessAsync);

            await using var check = await LocalDatabase.CreateAsync(dir, keys);
            await AssertEmpty(check);
        }

        LocalDatabase.DeleteDirectory(dir);
    }

    private static async Task AssertEmpty(LocalDatabase db)
    {
        var counts = await db.WithDbAsync(async ctx => new[]
        {
            await ctx.Tenants.CountAsync(),
            await ctx.BusinessProfiles.CountAsync(),
            await ctx.Branches.CountAsync(),
            await ctx.Devices.CountAsync(),
            await ctx.SyncOutbox.CountAsync(),
            await ctx.AppSettings.CountAsync(),
            await ctx.AuditLogs.CountAsync(),
        });
        counts.ShouldAllBe(c => c == 0);
    }
}
