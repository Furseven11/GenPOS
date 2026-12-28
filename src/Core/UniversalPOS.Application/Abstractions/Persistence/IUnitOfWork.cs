namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>
/// Runs work in one database transaction. Everything staged by repositories, the outbox writer and the
/// audit log inside <paramref name="work"/> is committed together, or nothing is.
/// </summary>
public interface IUnitOfWork
{
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);

    /// <summary>
    /// The same for downloads: waits until nobody at the till is saving, and lets anyone who starts meanwhile go first
    /// (docs/SPRINT-20.md). Keep <paramref name="work"/> short.
    /// </summary>
    Task ExecuteLowAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default) => ExecuteAsync(work, cancellationToken);
}
