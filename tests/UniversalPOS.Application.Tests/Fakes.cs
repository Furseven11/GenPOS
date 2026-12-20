using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Tests;

/// <summary>
/// In-memory store with transactional semantics: staged changes are only applied when the unit of work
/// completes without an exception.
/// </summary>
internal sealed class FakeStore : IUnitOfWork, ITenantRepository, IBusinessProfileRepository, IBranchRepository,
    IDeviceRepository, IAppSettingsRepository, IOutboxWriter, IOutboxQueries, IAuditLog
{
    private readonly List<Action> _staged = [];

    public List<Tenant> Tenants { get; } = [];
    public List<BusinessProfile> Profiles { get; } = [];
    public List<Branch> Branches { get; } = [];
    public List<Device> Devices { get; } = [];
    public Dictionary<string, string> Settings { get; } = [];
    public List<(string EventType, Guid AggregateId, object? Payload)> Outbox { get; } = [];
    public List<AuditEntry> Audit { get; } = [];

    public Func<string, Exception?>? FailOnEnqueue { get; set; }

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        _staged.Clear();
        await work(cancellationToken);
        foreach (var apply in _staged)
        {
            apply();
        }

        _staged.Clear();
    }

    public Task<bool> AnyAsync(CancellationToken cancellationToken = default) => Task.FromResult(Tenants.Count > 0);

    public Task<Tenant?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Tenants.FirstOrDefault(t => t.Id == id));

    public void Add(Tenant tenant) => _staged.Add(() => Tenants.Add(tenant));

    public Task<BusinessProfile?> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Profiles.FirstOrDefault(p => p.TenantId == tenantId));

    public void Add(BusinessProfile profile) => _staged.Add(() => Profiles.Add(profile));

    Task<Branch?> IBranchRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Branches.FirstOrDefault(b => b.Id == id));

    public void Add(Branch branch) => _staged.Add(() => Branches.Add(branch));

    Task<Device?> IDeviceRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Devices.FirstOrDefault(d => d.Id == id));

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
}

internal sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}
