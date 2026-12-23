namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>Pushes the outbox and pulls changes. Sprint 01: stub only; real engine in Phase 6–7.</summary>
public interface ISyncService
{
    Task<SyncRunResult> SyncNowAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Only downloads master data (staff, products, prices …), after any run that is going. Used while a joined device is
    /// being set up, when nobody can sign in yet.
    /// </summary>
    Task<SyncRunResult> DownloadAsync(CancellationToken cancellationToken = default);
}

public sealed record SyncRunResult(int Pushed, int Rejected, int Pulled, string? Error);

/// <summary>Placeholder until the sync engine exists. Never deletes or marks anything.</summary>
public sealed class NotConfiguredSyncService : ISyncService
{
    public Task<SyncRunResult> SyncNowAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new SyncRunResult(0, 0, 0, "Sync is not available yet."));

    public Task<SyncRunResult> DownloadAsync(CancellationToken cancellationToken = default) => SyncNowAsync(cancellationToken);
}
