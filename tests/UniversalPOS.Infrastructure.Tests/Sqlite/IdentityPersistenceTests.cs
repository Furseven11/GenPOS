using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Infrastructure.Security;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

public sealed class IdentityPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;

    public async Task InitializeAsync() => _db = await LocalDatabase.CreateAsync();

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _db.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task InScopeAsync(Func<IServiceProvider, Task> action) => InScopeAsync(async sp =>
    {
        await action(sp);
        return 0;
    });

    [Fact]
    public async Task Owner_roles_and_settings_are_stored_with_the_business()
    {
        await _db.CreateBusinessAsync();

        var (owner, roles, settingsRows) = await _db.WithDbAsync(async db => (
            await db.Users.SingleAsync(),
            await db.Roles.OrderBy(r => r.Code).ToListAsync(),
            await db.BusinessSettings.CountAsync(s => s.Key == "security")));

        owner.Username.ShouldBe(LocalDatabase.OwnerUsername);
        owner.Branches.Count.ShouldBe(1);
        owner.RoleAssignments.ShouldHaveSingleItem();
        roles.Select(r => r.Code).ShouldBe(["ADMIN", "CASHIER", "MANAGER", "OWNER"]);
        roles.Single(r => r.Code == "MANAGER").PermissionKeys.ShouldContain(Permissions.SecurityUnlockUser);
        settingsRows.ShouldBe(1);
    }

    [Fact]
    public async Task Pins_and_passwords_are_stored_only_as_pbkdf2_hashes()
    {
        await _db.CreateBusinessAsync();
        var owner = await _db.WithDbAsync(db => db.Users.SingleAsync());
        owner.PinHash.ShouldNotBeNull();
        owner.PinHash.ShouldNotContain(LocalDatabase.OwnerPin);
        owner.PasswordHash!.ShouldNotContain(LocalDatabase.OwnerPassword);
        owner.PinHash.ShouldStartWith("AQAAAAI"); // ASP.NET Core Identity v3 format (PBKDF2)

        // No plain PIN or password anywhere in the decrypted database: every text column of every table.
        var allText = await _db.WithDbAsync(async db =>
        {
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            var tables = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    tables.Add(r.GetString(0));
                }
            }

            var sb = new System.Text.StringBuilder();
            foreach (var t in tables)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT * FROM \"{t}\"";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    for (var i = 0; i < r.FieldCount; i++)
                    {
                        sb.Append(r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString()).Append('|');
                    }
                }
            }

            return sb.ToString();
        });

        allText.ShouldNotContain(LocalDatabase.OwnerPin);
        allText.ShouldNotContain(LocalDatabase.OwnerPassword);
    }

    [Fact]
    public async Task Lockout_survives_reopening_the_database()
    {
        await _db.CreateBusinessAsync();
        for (var i = 0; i < 5; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() =>
                InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, "000999")));
        }

        var dir = _db.Directory;
        var keys = _db.Keys;
        await _db.DisposeAsync();
        _db = await LocalDatabase.CreateAsync(dir, keys);

        var ex = await Should.ThrowAsync<SignInFailedException>(() =>
            InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin)));
        ex.Reason.ShouldBe(SignInFailureReason.LockedOut);
        (await _db.WithDbAsync(db => db.Users.SingleAsync())).FailedAttempts.ShouldBeGreaterThanOrEqualTo(5);
    }

    [Fact]
    public async Task Creating_a_user_writes_user_outbox_and_audit_atomically()
    {
        var business = await _db.CreateBusinessAsync();
        var session = _db.Services.GetRequiredService<ICurrentSession>();
        await InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        session.Current.ShouldNotBeNull();

        var cashierRole = await _db.WithDbAsync(db => db.Roles.Where(r => r.Code == SystemRoles.Cashier).Select(r => r.Id).SingleAsync());
        var before = await _db.WithDbAsync(async db => (await db.Users.CountAsync(), await db.SyncOutbox.CountAsync(), await db.AuditLogs.CountAsync()));

        await InScopeAsync(sp => sp.GetRequiredService<UserManagementHandler>().CreateAsync(new CreateUserCommand(
            "carl", "Carl Cashier", "975310", null, [business.BranchId], [new RoleAssignmentInput(cashierRole, null)])));

        var after = await _db.WithDbAsync(async db => (await db.Users.CountAsync(), await db.SyncOutbox.CountAsync(), await db.AuditLogs.CountAsync()));
        after.ShouldBe((before.Item1 + 1, before.Item2 + 1, before.Item3 + 1));

        // Forced failure: duplicate username → nothing written.
        await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() =>
            InScopeAsync(sp => sp.GetRequiredService<UserManagementHandler>().CreateAsync(new CreateUserCommand(
                "carl", "Carl Again", "975310", null, [business.BranchId], [new RoleAssignmentInput(cashierRole, null)]))));
        var final = await _db.WithDbAsync(async db => (await db.Users.CountAsync(), await db.SyncOutbox.CountAsync()));
        final.ShouldBe((after.Item1, after.Item2));
    }

    [Fact]
    public async Task Security_settings_are_versioned_not_overwritten()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(sp => sp.GetRequiredService<SecuritySettingsHandler>()
            .UpdateAsync(new UpdateSecuritySettingsCommand(4, 10, 8, 90, 12, SignInStyle.Username)));

        var current = await InScopeAsync(sp => sp.GetRequiredService<SecuritySettingsHandler>().GetAsync());
        current.MaxFailedAttempts.ShouldBe(4);
        current.MinPinLength.ShouldBe(8);
        (await _db.WithDbAsync(db => db.BusinessSettings.Where(s => s.Key == "security").Select(s => s.Version).OrderBy(v => v).ToListAsync())).ShouldBe([1, 2]);
    }

    [Fact]
    public async Task Upgrading_a_sprint_01_database_keeps_business_and_outbox_and_asks_for_an_owner()
    {
        await _db.CreateBusinessAsync();
        var outboxBefore = await _db.WithDbAsync(db => db.SyncOutbox.CountAsync());

        // Roll the schema back to Sprint 01 (drops the identity tables), as on a device that ran Sprint 01.
        await _db.ClearBuiltInListsAsync();
        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261212024101_InitialLocal");
            return 0;
        });
        var dir = _db.Directory;
        var keys = _db.Keys;
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        var backupsBefore = Directory.GetFiles(dir, "*.bak").Length;

        // App update: the initializer backs up the file and applies S2_Identity.
        _db = await LocalDatabase.CreateAsync(dir, keys);

        Directory.GetFiles(dir, "*.bak").Length.ShouldBe(backupsBefore + 1);
        (await _db.WithDbAsync(db => db.Tenants.CountAsync())).ShouldBe(1);
        (await _db.WithDbAsync(db => db.Devices.CountAsync())).ShouldBe(1);
        (await _db.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(outboxBefore);
        (await _db.WithDbAsync(db => db.Users.CountAsync())).ShouldBe(0);

        var state = await InScopeAsync(sp => sp.GetRequiredService<FirstUserHandler>().GetStartupStateAsync());
        state.ShouldBe(StartupState.NeedsFirstUser);

        await InScopeAsync(sp => sp.GetRequiredService<FirstUserHandler>()
            .CreateAsync(new FirstUserInput("owner", "Olivia", "135790", "owner-password-1")));
        (await InScopeAsync(sp => sp.GetRequiredService<FirstUserHandler>().GetStartupStateAsync())).ShouldBe(StartupState.Ready);
        (await _db.WithDbAsync(db => db.Roles.CountAsync())).ShouldBe(4);
    }
}

public sealed class CredentialHasherTests
{
    private readonly ICredentialHasher _hasher = new IdentityCredentialHasher();

    [Fact]
    public void Hash_is_never_the_input_and_verifies()
    {
        var hash = _hasher.Hash("135790");
        hash.ShouldNotContain("135790");
        _hasher.Verify(hash, "135790").ShouldBe(CredentialCheck.Success);
        _hasher.Verify(hash, "135791").ShouldBe(CredentialCheck.Failed);
    }

    [Fact]
    public void Two_hashes_of_the_same_pin_differ() => _hasher.Hash("135790").ShouldNotBe(_hasher.Hash("135790"));

    [Fact]
    public void Malformed_hash_fails_without_throwing() => _hasher.Verify("not-a-hash", "135790").ShouldBe(CredentialCheck.Failed);
}
