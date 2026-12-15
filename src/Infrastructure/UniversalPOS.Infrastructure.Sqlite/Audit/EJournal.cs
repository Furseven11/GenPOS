using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Audit;

/// <summary>hash = SHA-256(prev_hash + canonical entry), lower-case hex; one chain per device.</summary>
internal static class EJournalHash
{
    public static readonly string Genesis = new('0', 64);

    public static string Compute(EJournalRecord r)
    {
        const char sep = '\u001f';
        var canonical = string.Join(sep,
            r.Sequence.ToString(CultureInfo.InvariantCulture),
            r.Id.ToString("D"),
            UtcDateTimeOffsetToStringConverter.ToText(r.OccurredAt),
            r.TenantId.ToString("D"),
            r.BranchId.ToString("D"),
            r.DeviceId.ToString("D"),
            r.UserId?.ToString("D") ?? string.Empty,
            r.DocumentType,
            r.DocumentId.ToString("D"),
            r.DocumentNumber,
            r.Text);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(r.PrevHash + canonical)));
    }
}

/// <summary>Appends e-journal entries in the current unit of work and reads, checks and exports them.</summary>
internal sealed class EJournal(LocalDbContext db, IIdGenerator ids, IClock clock) : IEJournal
{
    public async Task AppendAsync(EJournalInput entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var tip = db.EJournal.Local
                      .Where(e => e.DeviceId == entry.DeviceId && db.Entry(e).State == EntityState.Added)
                      .MaxBy(e => e.Sequence)
                  ?? await db.EJournal.AsNoTracking()
                      .Where(e => e.DeviceId == entry.DeviceId)
                      .OrderByDescending(e => e.Sequence)
                      .FirstOrDefaultAsync(cancellationToken);
        var record = new EJournalRecord
        {
            Id = ids.NewId(),
            TenantId = entry.TenantId,
            BranchId = entry.BranchId,
            DeviceId = entry.DeviceId,
            Sequence = (tip?.Sequence ?? 0) + 1,
            UserId = entry.UserId,
            DocumentType = entry.DocumentType,
            DocumentId = entry.DocumentId,
            DocumentNumber = entry.DocumentNumber,
            Text = entry.Text,
            OccurredAt = clock.UtcNow,
            PrevHash = tip?.Hash ?? EJournalHash.Genesis,
        };
        record.Hash = EJournalHash.Compute(record);
        db.EJournal.Add(record);
    }

    public async Task<IReadOnlyList<EJournalItem>> ListAsync(EJournalQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.EJournal.AsNoTracking().Where(e => e.DeviceId == query.DeviceId && e.OccurredAt >= query.FromUtc && e.OccurredAt < query.ToUtc);
        if (query.DocumentType is { } type)
        {
            q = q.Where(e => e.DocumentType == type);
        }

        if (query.NumberContains is { } number)
        {
            var pattern = "%" + number.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal) + "%";
            q = q.Where(e => EF.Functions.Like(e.DocumentNumber, pattern, "\\"));
        }

        return await q.OrderBy(e => e.Sequence).Take(query.Take)
            .Select(e => new EJournalItem(e.Sequence, e.OccurredAt, e.DocumentType, e.DocumentId, e.DocumentNumber, e.UserId, e.Text, e.Hash))
            .ToListAsync(cancellationToken);
    }

    public async Task<EJournalVerification> VerifyAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var expectedPrev = EJournalHash.Genesis;
        long expectedSeq = 1;
        long checkedCount = 0;
        await foreach (var r in db.EJournal.AsNoTracking().Where(e => e.DeviceId == deviceId).OrderBy(e => e.Sequence).AsAsyncEnumerable()
                           .WithCancellation(cancellationToken))
        {
            if (r.Sequence != expectedSeq)
            {
                return new(false, checkedCount, expectedSeq, "An e-journal entry is missing (sequence gap).");
            }

            if (!string.Equals(r.PrevHash, expectedPrev, StringComparison.Ordinal))
            {
                return new(false, checkedCount, r.Sequence, "The link to the previous entry does not match.");
            }

            if (!string.Equals(EJournalHash.Compute(r), r.Hash, StringComparison.Ordinal))
            {
                return new(false, checkedCount, r.Sequence, "The entry was changed after it was written.");
            }

            expectedPrev = r.Hash;
            expectedSeq++;
            checkedCount++;
        }

        return new(true, checkedCount, null, null);
    }
}
