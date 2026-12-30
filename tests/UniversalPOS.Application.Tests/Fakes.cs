using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Tests;

/// <summary>
/// In-memory store with transactional semantics for additions: staged adds are only applied when the unit of
/// work completes without an exception. (Changes to already-loaded entities apply immediately, as with EF's
/// change tracker before SaveChanges.)
/// </summary>
internal sealed partial class FakeStore : IUnitOfWork, ITenantRepository, IBusinessProfileRepository, IBranchRepository,
    IDeviceRepository, IAppSettingsRepository, IOutboxWriter, IOutboxQueries, IAuditLog, IUserRepository, IRoleRepository,
    ISecuritySettingsRepository, IAuditLogQueries
{
    private readonly List<Action> _staged = [];

    private void Stage(Action apply) => _staged.Add(apply);
    private int _depth;

    public List<Tenant> Tenants { get; } = [];
    public List<BusinessProfile> Profiles { get; } = [];
    public List<Branch> Branches { get; } = [];
    public List<Device> Devices { get; } = [];
    public List<User> Users { get; } = [];
    public List<Role> Roles { get; } = [];
    public List<(Guid TenantId, SecuritySettings Settings)> SecuritySettingVersions { get; } = [];
    /// <summary>
    /// Pre-set so tests start without the ~300 built-in brands and categories (BuiltInListsTests clears it to test seeding).
    /// </summary>
    public Dictionary<string, string> Settings { get; } = new()
    {
        [Catalog.CatalogSeeder.BuiltInListsVersionKey] = Catalog.CatalogSeeder.BuiltInListsVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
    public List<(string EventType, Guid AggregateId, object? Payload)> Outbox { get; } = [];
    public List<AuditEntry> Audit { get; } = [];

    public Func<string, Exception?>? FailOnEnqueue { get; set; }

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        if (_depth > 0)
        {
            await work(cancellationToken);
            return;
        }

        _depth++;
        _staged.Clear();
        try
        {
            await work(cancellationToken);
            foreach (var apply in _staged)
            {
                apply();
            }
        }
        finally
        {
            _staged.Clear();
            ClearPending();
            ClearCompliancePending();
            ClearCashPending();
            ClearPurchasingPending();
            ClearEServicesPending();
            ClearGadgetsPending();
            _depth--;
        }
    }

    partial void ClearPending();

    partial void ClearCompliancePending();

    partial void ClearCashPending();

    partial void ClearPurchasingPending();

    partial void ClearEServicesPending();

    partial void ClearGadgetsPending();

    public Task<bool> AnyAsync(CancellationToken cancellationToken = default) => Task.FromResult(Tenants.Count > 0);

    public Task<Tenant?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Tenants.FirstOrDefault(t => t.Id == id));

    public void Add(Tenant tenant) => _staged.Add(() => Tenants.Add(tenant));

    public Task<BusinessProfile?> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Profiles.FirstOrDefault(p => p.TenantId == tenantId));

    public void Add(BusinessProfile profile) => _staged.Add(() => Profiles.Add(profile));

    Task<Branch?> IBranchRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Branches.FirstOrDefault(b => b.Id == id));

    Task<IReadOnlyList<Branch>> IBranchRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Branch>>(Branches.Where(b => b.TenantId == tenantId).ToList());

    public void Add(Branch branch) => _staged.Add(() => Branches.Add(branch));

    Task<Device?> IDeviceRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Devices.FirstOrDefault(d => d.Id == id));

    public Task<bool> AnyInBranchAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Devices.Any(d => d.BranchId == branchId));

    public void Add(Device device) => _staged.Add(() => Devices.Add(device));

    Task<string?> IAppSettingsRepository.GetAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(Settings.TryGetValue(key, out var v) ? v : null);

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        _staged.Add(() => Settings[key] = value);
        return Task.CompletedTask;
    }

    public Task<Guid> EnqueueAsync<TPayload>(string eventType, string aggregateType, Guid aggregateId, TPayload payload,
        CancellationToken cancellationToken = default)
    {
        if (FailOnEnqueue?.Invoke(eventType) is { } ex)
        {
            throw ex;
        }

        _staged.Add(() => Outbox.Add((eventType, aggregateId, payload)));
        return Task.FromResult(Guid.CreateVersion7());
    }

    public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult(Outbox.Count);

    public Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        _staged.Add(() => Audit.Add(entry));
        return Task.CompletedTask;
    }

    Task<User?> IUserRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Users.FirstOrDefault(u => u.Id == id));

    public Task<User?> GetByUsernameAsync(Guid tenantId, string normalizedUsername, CancellationToken cancellationToken = default) =>
        Task.FromResult(Users.FirstOrDefault(u => u.TenantId == tenantId && u.Username == normalizedUsername));

    Task<IReadOnlyList<User>> IUserRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<User>>(Users.Where(u => u.TenantId == tenantId).ToList());

    Task<bool> IUserRepository.AnyAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Users.Any(u => u.TenantId == tenantId));

    public void Add(User user) => _staged.Add(() => Users.Add(user));

    Task<Role?> IRoleRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Roles.FirstOrDefault(r => r.Id == id));

    Task<IReadOnlyList<Role>> IRoleRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Role>>(Roles.Where(r => r.TenantId == tenantId).ToList());

    public void Add(Role role) => _staged.Add(() => Roles.Add(role));

    Task<SecuritySettings> ISecuritySettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(SecuritySettingVersions.LastOrDefault(s => s.TenantId == tenantId).Settings ?? SecuritySettings.Default);

    public Task SaveAsync(Guid tenantId, SecuritySettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        _staged.Add(() => SecuritySettingVersions.Add((tenantId, settings)));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AuditLogItem>> ListAsync(AuditLogQuery query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuditLogItem>>(Audit
            .Select((a, i) => new AuditLogItem(i + 1, DateTimeOffset.UnixEpoch, a.Action, a.EntityType, a.EntityId, a.UserId,
                a.BranchId, a.OldValues, a.NewValues))
            .Where(a => query.ActionPrefix is null || a.Action.StartsWith(query.ActionPrefix, StringComparison.Ordinal))
            .Reverse().Take(query.Take).ToList());

    public Task<IReadOnlyList<AuditLogItem>> AfterAsync(long sequence, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuditLogItem>>(Audit
            .Select((a, i) => new AuditLogItem(i + 1, DateTimeOffset.UnixEpoch, a.Action, a.EntityType, a.EntityId, a.UserId,
                a.BranchId, a.OldValues, a.NewValues, Guid.CreateVersion7(), a.DeviceId))
            .Where(a => a.Sequence > sequence).Take(max).ToList());
}

internal sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = now;

    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}

/// <summary>A phone whose reader always accepts the finger, unless <see cref="Fail"/> says otherwise.</summary>
internal sealed class FakeFingerprintVault : UniversalPOS.Application.Abstractions.Devices.IFingerprintVault
{
    private (Guid UserId, byte[] Secret)? _inside;

    public UniversalPOS.Application.Abstractions.Devices.FingerprintSupport Support { get; set; } =
        UniversalPOS.Application.Abstractions.Devices.FingerprintSupport.Ready;

    public UniversalPOS.Application.Abstractions.Devices.FingerprintFailure? Fail { get; set; }

    /// <summary>Runs while the phone's window is open.</summary>
    public Action? WhileAsking { get; set; }

    public UniversalPOS.Application.Abstractions.Devices.FingerprintSupport GetSupport() => Support;

    public Task<Guid?> GetUserIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(_inside?.UserId);

    public Task SealAsync(Guid userId, byte[] secret, UniversalPOS.Application.Abstractions.Devices.FingerprintPrompt prompt,
        CancellationToken cancellationToken = default)
    {
        Ask();
        _inside = (userId, secret);
        return Task.CompletedTask;
    }

    public Task<byte[]> OpenAsync(UniversalPOS.Application.Abstractions.Devices.FingerprintPrompt prompt, CancellationToken cancellationToken = default)
    {
        Ask();
        return Task.FromResult(_inside!.Value.Secret);
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        _inside = null;
        return Task.CompletedTask;
    }

    private void Ask()
    {
        WhileAsking?.Invoke();
        if (Fail is { } failure)
        {
            throw new UniversalPOS.Application.Abstractions.Devices.FingerprintException(failure);
        }
    }
}

/// <summary>Fast fake hasher for unit tests. The real PBKDF2 hasher is tested in Infrastructure.Tests.</summary>
internal sealed class FakeHasher : ICredentialHasher
{
    public string Hash(string secret) => "fake$" + new string(secret.Reverse().ToArray());

    public CredentialCheck Verify(string hash, string secret) =>
        hash == Hash(secret) ? CredentialCheck.Success : CredentialCheck.Failed;
}

/// <summary>Backup files are tested on real databases (Infrastructure.Tests); here they only need to resolve.</summary>
internal sealed class FakeBackup : UniversalPOS.Application.Backup.IBackupArchive, UniversalPOS.Application.Backup.IRestoreState,
    UniversalPOS.Application.Backup.IBackupSecretStore
{
    public string? Passphrase { get; set; }

    public Task<UniversalPOS.Application.Backup.BackupManifest> WriteAsync(Stream output, string passphrase,
        UniversalPOS.Application.Backup.BackupSource source, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<UniversalPOS.Application.Backup.IOpenedBackup> OpenAsync(Stream input, string passphrase, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<UniversalPOS.Application.Backup.PendingRestore?> GetAppliedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<UniversalPOS.Application.Backup.PendingRestore?>(null);

    public Task MarkFinishedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ClearTerminalRecordsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<string> SavePhotoAsync(byte[] content, CancellationToken cancellationToken = default) => Task.FromResult("photo.jpg");

    public Task<string?> GetPassphraseAsync(CancellationToken cancellationToken = default) => Task.FromResult(Passphrase);

    public Task SetPassphraseAsync(string? passphrase, CancellationToken cancellationToken = default)
    {
        Passphrase = passphrase;
        return Task.CompletedTask;
    }
}

/// <summary>Taking deleted records off a device is tested on the real database (DeviceToCloudTests.Deleting).</summary>
internal sealed class FakeUnusedRecords : UniversalPOS.Application.Abstractions.Persistence.IUnusedRecords
{
    public Task<UniversalPOS.Application.Abstractions.Persistence.UnusedRecordResult> RemoveAsync(string kind, Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(UniversalPOS.Application.Abstractions.Persistence.UnusedRecordResult.NotHere);
}

/// <summary>DI container wired like the app, with the fake store behind every repository.</summary>
internal sealed class TestApp : IDisposable
{
    public TestApp()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IClock>(Clock);
        services.AddSingleton<UniversalPOS.Application.Devices.IFreshStart, NoFreshStart>();
        services.AddUniversalPosApplication();
        services.AddSingleton(Store);
        services.AddSingleton<UniversalPOS.Application.Abstractions.Devices.IFingerprintVault>(Fingerprint);
        services.AddSingleton<ICredentialHasher, FakeHasher>();
        foreach (var type in typeof(FakeStore).GetInterfaces())
        {
            services.AddSingleton(type, Store);
        }

        foreach (var type in typeof(FakeCloud).GetInterfaces())
        {
            services.AddSingleton(type, Cloud);
        }

        foreach (var type in typeof(FakeBackup).GetInterfaces())
        {
            services.AddSingleton(type, Backup);
        }

        services.AddSingleton<UniversalPOS.Application.Abstractions.Persistence.IUnusedRecords, FakeUnusedRecords>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.IOutboxSender, FakeSyncUpload>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudSyncApi, FakeSyncUpload>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ISharedStockStore, FakeSharedStock>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudCounterApi, FakeCounterApi>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudTransferApi>(Transfers);
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudGadgetApi, FakeGadgetApi>();

        Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }

    public FakeStore Store { get; } = new();

    public FakeCloud Cloud { get; } = new();

    public FakeFingerprintVault Fingerprint { get; } = new();

    public FakeBackup Backup { get; } = new();

    public FakeTransferApi Transfers { get; } = new();

    public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 12, 1, 0, 0, TimeSpan.Zero));

    public ServiceProvider Services { get; }

    public T Get<T>() where T : notnull => Services.CreateScope().ServiceProvider.GetRequiredService<T>();

    public void Dispose() => Services.Dispose();
}

/// <summary>Fake cloud: records requests and returns canned answers, or throws a configured problem.</summary>
internal sealed class FakeCloud : UniversalPOS.Application.Abstractions.Devices.ICloudDeviceApi,
    UniversalPOS.Application.Abstractions.Devices.IDeviceKeyStore, UniversalPOS.Application.Abstractions.Devices.IDeviceCredentialVault,
    UniversalPOS.Application.Abstractions.Devices.IHardwareIdentity, UniversalPOS.Application.Abstractions.Devices.IDeviceSignatureVerifier
{
    /// <summary>The plan this fake cloud gives out; null = a server from before plans existed.</summary>
    public UniversalPOS.Contracts.Devices.LicencePayload? Plan { get; set; }

    public string? Hash => "HARDWARE";

    public bool IsSupportedPublicKey(string publicKeySpkiBase64) => true;

    public bool Verify(string publicKeySpkiBase64, byte[] data, string signatureBase64) => signatureBase64 == "good";

    public static UniversalPOS.Contracts.Devices.SignedLicence Sign(UniversalPOS.Contracts.Devices.LicencePayload plan, string signature = "good") =>
        new(System.Text.Json.JsonSerializer.Serialize(plan, System.Text.Json.JsonSerializerOptions.Web), signature, "KEY");

    public Task<UniversalPOS.Contracts.Devices.SignedLicence> GetLicenceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        FailWith is not null ? throw FailWith
        : Plan is not null ? Task.FromResult(Sign(Plan))
        : throw new UniversalPOS.Application.Devices.CloudRequestException(string.Empty, 404, "no plans");

    public Task<UniversalPOS.Contracts.Devices.CheckDeviceCodeResponse> CheckCodeAsync(UniversalPOS.Contracts.Devices.CheckDeviceCodeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task LeaveAsync(string accessToken, UniversalPOS.Contracts.Devices.LeaveDeviceRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<UniversalPOS.Contracts.Devices.MoveDeviceResponse> MoveAsync(string accessToken, UniversalPOS.Contracts.Devices.MoveDeviceRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public List<UniversalPOS.Contracts.Devices.AppProblemDto> Reported { get; } = [];

    public Task ReportProblemsAsync(string accessToken, UniversalPOS.Contracts.Devices.ReportAppProblemsRequest request, CancellationToken cancellationToken = default)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Reported.AddRange(request.Problems);
        return Task.CompletedTask;
    }

    public List<UniversalPOS.Contracts.Devices.EnrolDeviceRequest> Enrolments { get; } = [];
    public UniversalPOS.Application.Abstractions.Devices.StoredDeviceCredential? Stored { get; set; }
    public UniversalPOS.Application.Devices.CloudRequestException? FailWith { get; set; }
    public UniversalPOS.Contracts.Devices.BusinessSnapshotDto? JoinSnapshot { get; set; }
    public int Refreshes { get; private set; }
    public string? PublicKey { get; private set; }

    public Task<UniversalPOS.Contracts.Devices.EnrolDeviceResponse> EnrolAsync(UniversalPOS.Contracts.Devices.EnrolDeviceRequest request,
        CancellationToken cancellationToken = default)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Enrolments.Add(request);
        var snapshot = request.Business ?? JoinSnapshot ?? throw new InvalidOperationException("No snapshot configured.");
        return Task.FromResult(new UniversalPOS.Contracts.Devices.EnrolDeviceResponse(request.Device.DeviceId, snapshot.TenantId,
            snapshot.BranchId, snapshot, Tokens("r0"),
            Plan is null ? null : Sign(Plan = Plan with { DeviceId = request.Device.DeviceId, TenantId = snapshot.TenantId })));
    }

    public Task<UniversalPOS.Contracts.Devices.TokenNonceResponse> GetNonceAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        FailWith is not null
            ? throw FailWith
            : Task.FromResult(new UniversalPOS.Contracts.Devices.TokenNonceResponse("nonce", DateTimeOffset.UtcNow.AddMinutes(2)));

    public Task<UniversalPOS.Contracts.Devices.TokenResponse> RefreshAsync(UniversalPOS.Contracts.Devices.RefreshTokenRequest request,
        CancellationToken cancellationToken = default)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Refreshes++;
        return Task.FromResult(Tokens("r" + Refreshes));
    }

    public Task<UniversalPOS.Contracts.Devices.DeviceStatusResponse> GetStatusAsync(string accessToken, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UniversalPOS.Contracts.Devices.DeviceStatusResponse(Guid.Empty, Guid.Empty, Guid.Empty, "active", DateTimeOffset.UtcNow));

    public Task<string> CreateKeyAsync(CancellationToken cancellationToken = default) => Task.FromResult(PublicKey = "PUBKEY");

    public Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken = default) => Task.FromResult(PublicKey);

    public Task<byte[]> SignAsync(byte[] data, CancellationToken cancellationToken = default) => Task.FromResult(new byte[] { 1, 2, 3 });

    Task<UniversalPOS.Application.Abstractions.Devices.StoredDeviceCredential?> UniversalPOS.Application.Abstractions.Devices.IDeviceCredentialVault.GetAsync(
        CancellationToken cancellationToken) => Task.FromResult(Stored);

    public Task SaveAsync(UniversalPOS.Application.Abstractions.Devices.StoredDeviceCredential credential, CancellationToken cancellationToken = default)
    {
        Stored = credential;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        Stored = null;
        return Task.CompletedTask;
    }

    private static UniversalPOS.Contracts.Devices.TokenResponse Tokens(string refresh) =>
        new("access-" + refresh, DateTimeOffset.UtcNow.AddMinutes(10), refresh, DateTimeOffset.UtcNow.AddDays(30));
}

/// <summary>Upload side of sync (Sprint 10, tested against SQLite in the Infrastructure tests): an empty outbox here.</summary>
internal sealed class FakeSyncUpload : UniversalPOS.Application.Abstractions.Sync.IOutboxSender, UniversalPOS.Application.Abstractions.Sync.ICloudSyncApi
{
    public Task<UniversalPOS.Contracts.Sync.PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UniversalPOS.Contracts.Sync.PullResponse("master", after, false, []));

    public Task<IReadOnlyList<UniversalPOS.Application.Abstractions.Sync.OutboxItem>> NextBatchAsync(int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UniversalPOS.Application.Abstractions.Sync.OutboxItem>>([]);

    public Task MarkAckedAsync(IReadOnlyCollection<Guid> eventIds, DateTimeOffset at, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task MarkRejectedAsync(Guid eventId, string error, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task MarkFailedAsync(IReadOnlyCollection<Guid> eventIds, string error, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<UniversalPOS.Application.Abstractions.Sync.OutboxSummary> SummaryAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UniversalPOS.Application.Abstractions.Sync.OutboxSummary(0, 0, null, null));

    public Task<UniversalPOS.Contracts.Sync.PushBatchResponse> PushAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class FakeCounterApi : UniversalPOS.Application.Abstractions.Sync.ICloudCounterApi
{
    public Task<UniversalPOS.Contracts.Sync.CounterChoicesResponse> CountersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UniversalPOS.Contracts.Sync.CounterChoicesResponse([]));

    public Task<UniversalPOS.Contracts.Sync.TakeOverResponse> ContinueAsync(Guid fromDeviceId, CancellationToken cancellationToken = default) =>
        throw new UniversalPOS.Application.Devices.CloudRequestException(string.Empty, 409, "No counter to continue.");
}

/// <summary>Moving to another branch is tested on a real database (DeviceToCloudTests.Move).</summary>
internal sealed class NoFreshStart : UniversalPOS.Application.Devices.IFreshStart
{
    public Task RequestAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
