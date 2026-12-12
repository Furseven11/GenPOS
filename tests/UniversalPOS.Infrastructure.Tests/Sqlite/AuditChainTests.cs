using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

public sealed class AuditChainTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;

    public async Task InitializeAsync()
    {
        _db = await LocalDatabase.CreateAsync();
        await _db.CreateBusinessAsync();
        await AppendAsync(3);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    private async Task AppendAsync(int count)
    {
        await using var scope = _db.Services.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        await uow.ExecuteAsync(async ct =>
        {
            for (var i = 0; i < count; i++)
            {
                await audit.AppendAsync(new AuditEntry("settings.changed", "app_setting", Guid.CreateVersion7(),
                    NewValues: $$"""{"i":{{i}}}"""), ct);
            }
        });
    }

    private async Task<AuditChainVerification> VerifyAsync()
    {
        await using var scope = _db.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditChainVerifier>().VerifyAsync();
    }

    [Fact]
    public async Task Untouched_chain_verifies()
    {
        var result = await VerifyAsync();
        result.IsValid.ShouldBeTrue();
        result.EntriesChecked.ShouldBe(5); // business created + owner created + 3 appended
    }

    [Fact]
    public async Task Entries_link_to_previous_hash()
    {
        var entries = await _db.WithDbAsync(db => db.AuditLogs.OrderBy(a => a.Sequence).ToListAsync());
        entries[0].PrevHash.ShouldBe(new string('0', 64));
        for (var i = 1; i < entries.Count; i++)
        {
            entries[i].PrevHash.ShouldBe(entries[i - 1].Hash);
        }
    }

    [Fact]
    public async Task Database_blocks_updates_and_deletes_of_audit_entries()
    {
        await Should.ThrowAsync<SqliteException>(() =>
            _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE audit_logs SET action = 'x' WHERE sequence = 2")));
        await Should.ThrowAsync<SqliteException>(() =>
            _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM audit_logs WHERE sequence = 2")));
    }

    [Fact]
    public async Task Modified_entry_is_detected()
    {
        // An attacker with the key drops the trigger and edits an entry.
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "DROP TRIGGER trg_audit_logs_no_update; UPDATE audit_logs SET new_values = '{{\"i\":99}}' WHERE sequence = 3;"));

        var result = await VerifyAsync();
        result.IsValid.ShouldBeFalse();
        result.FirstBrokenSequence.ShouldBe(3);
    }

    [Fact]
    public async Task Deleted_entry_is_detected()
    {
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "DROP TRIGGER trg_audit_logs_no_delete; DELETE FROM audit_logs WHERE sequence = 2;"));

        var result = await VerifyAsync();
        result.IsValid.ShouldBeFalse();
        result.FirstBrokenSequence.ShouldBe(2);
    }
}
