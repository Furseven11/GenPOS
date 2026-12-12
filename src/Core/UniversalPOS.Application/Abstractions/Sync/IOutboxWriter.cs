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
}

public static class SyncEventTypes
{
    public const string TenantCreated = "organization.tenant.created";
    public const string BusinessProfileCreated = "organization.business_profile.created";
    public const string BranchCreated = "organization.branch.created";
    public const string DeviceRegistered = "identity.device.registered";
}
