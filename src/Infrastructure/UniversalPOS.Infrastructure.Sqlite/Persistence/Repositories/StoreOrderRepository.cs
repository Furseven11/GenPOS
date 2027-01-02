using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class StoreOrderRepository(LocalDbContext db, ISelfOrderRepository selfOrders) : IStoreOrderRepository
{
    public Task<StoreOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default) => db.StoreOrders.FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

    public Task<StoreOrder?> FindByRequestAsync(Guid deviceId, Guid requestId, CancellationToken cancellationToken = default) =>
        db.StoreOrders.FirstOrDefaultAsync(o => o.DeviceId == deviceId && o.RequestId == requestId, cancellationToken);

    public Task<StoreOrder?> FindByLinkAsync(Guid deviceId, string link, CancellationToken cancellationToken = default) =>
        db.StoreOrders.FirstOrDefaultAsync(o => o.DeviceId == deviceId && o.Link == link, cancellationToken);

    public async Task<IReadOnlyList<StoreOrder>> ListOpenAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        await db.StoreOrders.Where(o => o.DeviceId == deviceId && (o.Status == StoreOrderStatus.New || o.Status == StoreOrderStatus.Held)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<StoreOrder>> ListClosedSinceAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) =>
        await db.StoreOrders.AsNoTracking().Where(o => o.DeviceId == deviceId && o.ClosedAt != null && o.ClosedAt >= fromUtc).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<StoreOrder>> ListToForgetAsync(Guid deviceId, DateTimeOffset closedBeforeUtc, CancellationToken cancellationToken = default) =>
        await db.StoreOrders.Where(o => o.DeviceId == deviceId && o.ErasedAt == null && o.ClosedAt != null && o.ClosedAt <= closedBeforeUtc).ToListAsync(cancellationToken);

    /// <summary>One row of numbers with the food orders, so two customers at one counter never get the same.</summary>
    public Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) =>
        selfOrders.LastNumberAsync(deviceId, fromUtc, cancellationToken);

    public void Add(StoreOrder order) => db.StoreOrders.Add(order);

    public Task RemoveClosedBeforeAsync(Guid deviceId, DateTimeOffset beforeUtc, CancellationToken cancellationToken = default) =>
        db.StoreOrders.Where(o => o.DeviceId == deviceId && o.ClosedAt != null && o.ClosedAt < beforeUtc).ExecuteDeleteAsync(cancellationToken);
}
