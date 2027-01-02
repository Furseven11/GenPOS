using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Sync;

/// <summary>Shared stock on the device (docs/SPRINT-20.md): <c>sync_cursors</c>, and <c>sync_inbox</c> for what waits for its product.</summary>
internal sealed class SharedStockStore(LocalDbContext db, IIdGenerator ids) : ISharedStockStore
{
    private const string MovementStream = "stock";
    private const string LevelStream = "stock_level";
    private const string ExpiryStream = "stock_expiry";

    public Task<long> CursorAsync(string stream, CancellationToken cancellationToken = default) =>
        db.SyncCursors.AsNoTracking().Where(c => c.Stream == stream).Select(c => c.LastSequence).FirstOrDefaultAsync(cancellationToken);

    public async Task SetCursorAsync(string stream, long cursor, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var row = await db.SyncCursors.FirstOrDefaultAsync(c => c.Stream == stream, cancellationToken);
        if (row is null)
        {
            db.SyncCursors.Add(row = new SyncCursor { Stream = stream });
        }

        row.LastSequence = cursor;
        row.UpdatedAt = now;
    }

    public async Task<StockOnDevice> LoadAsync(Guid branchId, IReadOnlyCollection<Guid> movementIds, IReadOnlyCollection<Guid> productIds,
        IReadOnlyCollection<Guid> unitIds, CancellationToken cancellationToken = default)
    {
        var movements = new Dictionary<Guid, BusinessArea>();
        foreach (var chunk in movementIds.Chunk(500))
        {
            foreach (var m in await db.StockMovements.AsNoTracking().Where(m => chunk.Contains(m.Id)).Select(m => new { m.Id, m.Area }).ToListAsync(cancellationToken))
            {
                movements[m.Id] = m.Area;
            }
        }

        var products = new Dictionary<Guid, Guid>();
        var balances = new Dictionary<(Guid, BusinessArea), Domain.Inventory.StockBalance>();
        var areas = new Dictionary<Guid, BusinessArea>();
        foreach (var chunk in productIds.Chunk(500))
        {
            foreach (var p in await db.Products.AsNoTracking().IgnoreAutoIncludes().Where(p => chunk.Contains(p.Id)).Select(p => new { p.Id, p.BaseUnitId, p.Areas })
                         .ToListAsync(cancellationToken))
            {
                products[p.Id] = p.BaseUnitId;
                areas[p.Id] = p.Areas;
            }

            foreach (var b in await db.StockBalances.Where(b => b.BranchId == branchId && chunk.Contains(b.ProductId)).ToListAsync(cancellationToken))
            {
                balances[(b.ProductId, b.Area)] = b;
            }
        }

        var units = await db.Units.AsNoTracking().Where(u => unitIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(cancellationToken);
        return new StockOnDevice(movements, products, units.ToHashSet(), balances, areas);
    }

    public async Task<IReadOnlyList<WaitingStock>> WaitingAsync(int max, CancellationToken cancellationToken = default)
    {
        // Only those whose product has arrived, so a long list that waits costs nothing on each run.
        var rows = await db.SyncInbox.AsNoTracking().Where(x => x.Status == OutboxStatus.Pending && (x.Stream == MovementStream || x.Stream == LevelStream || x.Stream == ExpiryStream))
            .OrderBy(x => x.ReceivedAt).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var items = rows.Select(x => x.Stream switch
        {
            LevelStream => new WaitingStock(null, JsonSerializer.Deserialize<StockLevelDto>(x.Payload!, OutboxWriter.PayloadJson)),
            ExpiryStream => new WaitingStock(null, null, JsonSerializer.Deserialize<StockExpiryDto>(x.Payload!, OutboxWriter.PayloadJson)),
            _ => new WaitingStock(JsonSerializer.Deserialize<StockMovementDto>(x.Payload!, OutboxWriter.PayloadJson), null),
        }).ToList();
        var wanted = items.Select(i => i.ProductId).ToHashSet();
        var here = new HashSet<Guid>();
        foreach (var chunk in wanted.Chunk(500))
        {
            here.UnionWith(await db.Products.AsNoTracking().IgnoreAutoIncludes().Where(p => chunk.Contains(p.Id)).Select(p => p.Id).ToListAsync(cancellationToken));
        }

        return items.Where(i => here.Contains(i.ProductId)).Take(max).ToList();
    }

    public Task<int> CountWaitingAsync(CancellationToken cancellationToken = default) =>
        db.SyncInbox.AsNoTracking().CountAsync(x => x.Status == OutboxStatus.Pending && (x.Stream == MovementStream || x.Stream == LevelStream || x.Stream == ExpiryStream), cancellationToken);

    public async Task WaitAsync(WaitingStock item, string reason, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var id = item.Key;
        var row = db.SyncInbox.Local.FirstOrDefault(x => x.EventId == id) ?? await db.SyncInbox.FirstOrDefaultAsync(x => x.EventId == id, cancellationToken);
        if (row is null)
        {
            db.SyncInbox.Add(row = new InboxRecord
            {
                Id = ids.NewId(), EventId = id, Stream = item.Movement is not null ? MovementStream : item.Expiry is not null ? ExpiryStream : LevelStream, ReceivedAt = now, Status = OutboxStatus.Pending,
            });
        }

        row.Payload = item.Movement is not null ? JsonSerializer.Serialize(item.Movement, OutboxWriter.PayloadJson)
            : item.Expiry is not null ? JsonSerializer.Serialize(item.Expiry, OutboxWriter.PayloadJson) : JsonSerializer.Serialize(item.Level, OutboxWriter.PayloadJson);
        row.Reason = reason.Length <= 300 ? reason : reason[..300];
        row.Status = OutboxStatus.Pending;
        row.ProcessedAt = null;
    }

    public async Task DoneAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        // The record itself is in the ledger now; the note that it waited is not needed any more.
        foreach (var chunk in ids.Chunk(500))
        {
            await db.SyncInbox.Where(x => chunk.Contains(x.EventId)).ExecuteDeleteAsync(cancellationToken);
        }
    }

    public Task MoveAsync(Guid movementId, BusinessArea area, CancellationToken cancellationToken = default) =>
        db.StockMovements.Where(m => m.Id == movementId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Area, area), cancellationToken);

    public async Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Area), StockTotalDto>> LedgerTotalsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<TotalRow>($"""
            SELECT product_id AS product_id, area AS area, SUM(quantity_delta) AS on_hand, COUNT(*) AS movement_count FROM stock_movements WHERE branch_id = {branchId}
            GROUP BY product_id, area
            """).ToListAsync(cancellationToken)).ToDictionary(r => (r.ProductId, (BusinessArea)r.Area),
            r => new StockTotalDto(r.ProductId, r.OnHand / 10_000m, r.MovementCount, Area: ((BusinessArea)r.Area).ToString()));

    public async Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Area), StockTotalDto>> BalanceTotalsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        (await db.StockBalances.AsNoTracking().Where(b => b.BranchId == branchId).Select(b => new { b.ProductId, b.Area, b.OnHand, b.MovementCount })
            .ToListAsync(cancellationToken)).ToDictionary(b => (b.ProductId, b.Area), b => new StockTotalDto(b.ProductId, b.OnHand.Value, b.MovementCount, Area: b.Area.ToString()));

    /// <summary>Quantities are stored ×10,000.</summary>
    private sealed record TotalRow(Guid ProductId, int Area, long OnHand, long MovementCount);
}
