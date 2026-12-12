using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

internal sealed class UnitOfWork(LocalDbContext db) : IUnitOfWork
{
    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (db.Database.CurrentTransaction is not null)
        {
            // Nested: the outer unit of work commits.
            await work(cancellationToken);
            return;
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await work(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
