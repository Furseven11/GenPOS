using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

internal sealed class UnitOfWork(LocalDbContext db, WriteGate gate, OutboxSignal signal) : IUnitOfWork
{
    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default) => RunAsync(work, low: false, cancellationToken);

    public Task ExecuteLowAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default) => RunAsync(work, low: true, cancellationToken);

    private async Task RunAsync(Func<CancellationToken, Task> work, bool low, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (db.Database.CurrentTransaction is not null)
        {
            // Nested: the outer unit of work commits.
            await work(cancellationToken);
            return;
        }

        using var pass = await gate.EnterAsync(low, cancellationToken);
        db.HasNewOutboxRows = false;
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await work(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            if (db.HasNewOutboxRows)
            {
                signal.Raise();
            }
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
