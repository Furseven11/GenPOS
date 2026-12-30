namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>
/// Stages a sync event in the same unit of work as the business change (outbox pattern).
/// Must be called inside <see cref="Persistence.IUnitOfWork.ExecuteAsync"/>.
/// </summary>
public interface IOutboxWriter
{
    Task<Guid> EnqueueAsync<TPayload>(
        string eventType,
        string aggregateType,
        Guid aggregateId,
        TPayload payload,
        CancellationToken cancellationToken = default);
}

public interface IOutboxQueries
{
    Task<int> CountPendingAsync(CancellationToken cancellationToken = default);

    /// <summary>False only while no upload of this record was ever tried, so the server can't have it.</summary>
    Task<bool> WasTriedAsync(string eventType, Guid aggregateId, CancellationToken cancellationToken = default);
}

public static class SyncEventTypes
{
    public const string TenantCreated = "organization.tenant.created";
    public const string BusinessProfileCreated = "organization.business_profile.created";
    public const string BranchCreated = "organization.branch.created";
    public const string DeviceRegistered = "identity.device.registered";
    public const string BusinessProfileUpdated = "organization.business_profile.updated";
    public const string BranchUpdated = "organization.branch.updated";
    public const string RoleCreated = "identity.role.created";
    public const string RoleUpdated = "identity.role.updated";
    public const string UserCreated = "identity.user.created";
    public const string UserUpdated = "identity.user.updated";
    public const string SecuritySettingsUpdated = "organization.security_settings.updated";

    /// <summary>The device's numbering and accumulated totals (Sprint 10 Step 3c), sent when they changed.</summary>
    public const string TerminalState = "compliance.terminal_state";

    /// <summary>The settings of the counter that sends it (docs/SPRINT-40.md), when they changed.</summary>
    public const string CounterSettings = "device.counter_settings";
}
