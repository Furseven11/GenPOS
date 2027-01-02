using System.Globalization;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Purchasing;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Supplier accounts on the portal (docs/SPRINT-29.md): the counters' uploaded lines and the portal's own, in one ledger.</summary>
internal sealed class PortalSupplierStore(CloudDbContext db) : IPortalSupplierStore
{
    public async Task<IReadOnlyList<PortalSupplierLine>> LinesAsync(Guid tenantId, Guid supplierId, int max, CancellationToken cancellationToken = default) =>
        await Read(db.SupplierLedger.Where(l => l.TenantId == tenantId && l.SupplierId == supplierId).OrderByDescending(l => l.OccurredAt)
            .ThenBy(l => l.Amount).ThenBy(l => l.Id).Take(max)).ToListAsync(cancellationToken);

    public Task<PortalSupplierLine?> LineAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        Read(db.SupplierLedger.Where(l => l.TenantId == tenantId && l.Id == id)).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<PortalSupplierLine>> OfDocumentAsync(Guid tenantId, Guid documentId, CancellationToken cancellationToken = default) =>
        await Read(db.SupplierLedger.Where(l => l.TenantId == tenantId && l.DocumentId == documentId).OrderByDescending(l => l.Amount)).ToListAsync(cancellationToken);

    private IQueryable<PortalSupplierLine> Read(IQueryable<CloudSupplierLedgerRecord> lines) =>
        lines.AsNoTracking().Select(l => new PortalSupplierLine(l.Id, l.BranchId, l.SupplierId, l.Type, l.Amount, l.DueDate, l.ReferenceNumber, l.Note, l.OccurredAt,
            l.DocumentId, l.PostedBy != null, db.SupplierLedger.Any(r => r.TenantId == l.TenantId && r.ReversalOfId == l.Id)));

    public async Task<PortalStockPosted> PostAsync(Guid tenantId, Guid storeId, Guid userId, PortalSupplierLinePost line, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, tenantId, cancellationToken);
        if (await db.SupplierLedger.AsNoTracking().FirstOrDefaultAsync(l => l.TenantId == tenantId && l.Id == line.Id, cancellationToken) is { } earlier)
        {
            return new PortalStockPosted(earlier.ReferenceNumber, null, AlreadyPosted: true);
        }

        string number;
        if (line.ReversalOfId is { } original)
        {
            if (await db.SupplierLedger.AnyAsync(l => l.TenantId == tenantId && l.ReversalOfId == original, cancellationToken))
            {
                return new PortalStockPosted(null, "This payment was already taken back.");
            }

            number = await db.SupplierLedger.Where(l => l.TenantId == tenantId && l.Id == original).Select(l => l.ReferenceNumber).FirstAsync(cancellationToken) ?? "?";
        }
        else if (await MissingAsync(db, tenantId, [line], cancellationToken) is { } problem)
        {
            return new PortalStockPosted(null, problem);
        }
        else
        {
            var next = await db.SupplierLedger.CountAsync(l => l.TenantId == tenantId && l.BranchId == storeId && l.PostedBy != null && l.DocumentId == null
                && l.Type == nameof(SupplierTransactionType.Payment), cancellationToken) + 1;
            number = string.Create(CultureInfo.InvariantCulture, $"WEB-P{next:00000}");
        }

        Add(db, tenantId, storeId, userId, null, number, [line], at);
        await db.SaveChangesAsync(cancellationToken);
        await CloudDeliveries.SettleAsync(db, tenantId, storeId, line.SupplierId, cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, storeId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new PortalStockPosted(number, null);
    }

    /// <summary>A supplier deleted since the page was opened. Taking a line back is always possible.</summary>
    internal static async Task<string?> MissingAsync(CloudDbContext db, Guid tenantId, IReadOnlyList<PortalSupplierLinePost> lines, CancellationToken ct)
    {
        var ids = lines.Where(l => l.ReversalOfId is null).Select(l => l.SupplierId).Distinct().ToList();
        var there = await db.Suppliers.CountAsync(s => s.TenantId == tenantId && s.DeletedAt == null && ids.Contains(s.Id), ct);
        return there == ids.Count ? null : "This supplier was deleted meanwhile. Nothing was saved.";
    }

    internal static void Add(CloudDbContext db, Guid tenantId, Guid storeId, Guid userId, Guid? documentId, string number, IReadOnlyList<PortalSupplierLinePost> lines,
        DateTimeOffset at) =>
        db.SupplierLedger.AddRange(lines.Select(l => new CloudSupplierLedgerRecord
        {
            Id = l.Id, TenantId = tenantId, BranchId = storeId, SupplierId = l.SupplierId, Type = l.Type, Amount = l.Amount, DueDate = l.DueDate, ReferenceNumber = number,
            OccurredAt = at, DocumentId = documentId, ReversalOfId = l.ReversalOfId, Note = l.Note, PostedBy = userId,
        }));

    /// <summary>The lock that deliveries and deleting take too.</summary>
    internal static Task LockAsync(CloudDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended('stock:' || {tenantId}::text, 0))", ct);
}
