using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>The app is cut off (no power) while an update changes the tables; the next start must finish the update.</summary>
public sealed class CutOffUpdateTests
{
    /// <summary>Copies the files as they are on the disk just before the last step's change: what is left when the power goes.</summary>
    private sealed class PowerCut(string databasePath, string into) : DbCommandInterceptor
    {
        public bool Happened { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Happened && command.CommandText.Contains("\"sold_at\"", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(into);
                foreach (var end in new[] { string.Empty, "-wal" })
                {
                    using var from = new FileStream(databasePath + end, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var to = File.Create(Path.Combine(into, Path.GetFileName(databasePath) + end));
                    from.CopyTo(to);
                }

                Happened = true;
            }

            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task An_update_cut_off_halfway_is_finished_at_the_next_start()
    {
        var first = await LocalDatabase.CreateAsync();
        var (dir, keys, path) = (first.Directory, first.Keys, first.DatabasePath);
        var cutDir = dir + "-cut";
        try
        {
            await first.CreateBusinessAsync();
            var steps = await first.WithDbAsync(async db =>
            {
                await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_S39_ServiceStock", StringComparison.Ordinal)).Last());
                return db.Database.GetMigrations().Count();
            });
            await first.DisposeAsync();

            var cut = new PowerCut(path, cutDir);
            await (await LocalDatabase.CreateAsync(dir, keys, s => s.ConfigureDbContext<LocalDbContext>(o => o.AddInterceptors(cut)))).DisposeAsync();
            cut.Happened.ShouldBeTrue();

            await using var after = await LocalDatabase.CreateAsync(cutDir, keys).WaitAsync(TimeSpan.FromSeconds(30));
            (await after.WithDbAsync(async db => (await db.Database.GetAppliedMigrationsAsync()).Count())).ShouldBe(steps);
            (await after.WithDbAsync(db => db.Tenants.Select(t => t.Name).SingleAsync())).ShouldBe("Acme Mart");
            (await after.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(LocalDatabase.NewBusinessOutboxCount); // nothing that waits to be sent is lost
        }
        finally
        {
            LocalDatabase.DeleteDirectory(dir);
            if (Directory.Exists(cutDir))
            {
                LocalDatabase.DeleteDirectory(cutDir);
            }
        }
    }

    /// <summary>The loading screen (docs/SPRINT-46.md): every update is counted, and an ordinary start only checks.</summary>
    [Fact]
    public async Task The_loading_screen_is_told_what_the_start_is_doing()
    {
        var first = await LocalDatabase.CreateAsync();
        try
        {
            await first.CreateBusinessAsync();
            var (before, all) = await first.WithDbAsync(async db =>
            {
                var old = db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_S39_ServiceStock", StringComparison.Ordinal)).ToList();
                await db.GetService<IMigrator>().MigrateAsync(old[^1]);
                return (old.Count, db.Database.GetMigrations().Count());
            });

            var told = new Told();
            await first.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(told);
            var updates = all - before;
            told.Steps.ShouldBe([
                new OpeningStep(OpeningWork.SavingCopy),
                .. Enumerable.Range(0, updates).Select(i => new OpeningStep(OpeningWork.Updating, i, updates)),
                new OpeningStep(OpeningWork.Checking)]);
            (await first.WithDbAsync(async db => (await db.Database.GetPendingMigrationsAsync()).Count())).ShouldBe(0);

            told.Steps.Clear();
            await first.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(told);
            told.Steps.ShouldBe([new OpeningStep(OpeningWork.Checking)]);
        }
        finally
        {
            await first.DisposeAsync();
            LocalDatabase.DeleteDirectory(first.Directory);
        }
    }

    private sealed class Told : IProgress<OpeningStep>
    {
        public List<OpeningStep> Steps { get; } = [];

        public void Report(OpeningStep value) => Steps.Add(value);
    }
}
