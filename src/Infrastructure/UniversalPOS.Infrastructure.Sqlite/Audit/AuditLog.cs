using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Audit;

/// <summary>Appends hash-chained audit entries in the current unit of work.</summary>
internal sealed class AuditLog(LocalDbContext db, IIdGenerator ids, IClock clock) : IAuditLog
{
    public async Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // The chain tip is the newest staged (not yet saved) entry, else the newest saved one.
        var tip = db.AuditLogs.Local
                      .Where(a => db.Entry(a).State == EntityState.Added)
                      .MaxBy(a => a.Sequence)
                  ?? await db.AuditLogs.AsNoTracking()
                      .OrderByDescending(a => a.Sequence)
                      .FirstOrDefaultAsync(cancellationToken);

        var record = new AuditLogRecord
        {
            Id = ids.NewId(),
            Sequence = (tip?.Sequence ?? 0) + 1,
            TenantId = entry.TenantId,
            BranchId = entry.BranchId,
            DeviceId = entry.DeviceId,
            UserId = entry.UserId,
            Action = entry.Action,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            OldValues = entry.OldValues,
            NewValues = entry.NewValues,
            OccurredAt = clock.UtcNow,
            PrevHash = tip?.Hash ?? AuditHash.Genesis,
        };
        record.Hash = AuditHash.Compute(record);
        db.AuditLogs.Add(record);
    }
}

internal sealed class AuditChainVerifier(LocalDbContext db) : IAuditChainVerifier
{
    public async Task<AuditChainVerification> VerifyAsync(CancellationToken cancellationToken = default)
    {
        var expectedPrev = AuditHash.Genesis;
        long expectedSeq = 1;
        long checkedCount = 0;

        await foreach (var r in db.AuditLogs.AsNoTracking().OrderBy(a => a.Sequence).AsAsyncEnumerable()
                           .WithCancellation(cancellationToken))
        {
            if (r.Sequence != expectedSeq)
            {
                return new(false, checkedCount, expectedSeq, "Missing audit entry (sequence gap).");
            }

            if (!string.Equals(r.PrevHash, expectedPrev, StringComparison.Ordinal))
            {
                return new(false, checkedCount, r.Sequence, "Previous-hash link does not match.");
            }

            if (!string.Equals(AuditHash.Compute(r), r.Hash, StringComparison.Ordinal))
            {
                return new(false, checkedCount, r.Sequence, "Entry content does not match its hash.");
            }

            expectedPrev = r.Hash;
            expectedSeq++;
            checkedCount++;
        }

        return new(true, checkedCount, null, null);
    }
}
