namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>
/// Runs work in one database transaction. Everything staged by repositories, the outbox writer and the
/// audit log inside <paramref name="work"/> is committed together, or nothing is.
/// </summary>
public interface IUnitOfWork
{
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);
}
