using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.Tests;

/// <summary>QR orders of the Store in memory.</summary>
internal sealed partial class FakeStore : IStoreOrderRepository
{
    public List<StoreOrder> StoreOrders { get; } = [];

    Task<StoreOrder?> IStoreOrderRepository.GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(StoreOrders.FirstOrDefault(o => o.Id == id));

    Task<StoreOrder?> IStoreOrderRepository.FindByRequestAsync(Guid deviceId, Guid requestId, CancellationToken cancellationToken) =>
        Task.FromResult(StoreOrders.FirstOrDefault(o => o.DeviceId == deviceId && o.RequestId == requestId));

    public Task<StoreOrder?> FindByLinkAsync(Guid deviceId, string link, CancellationToken cancellationToken = default) =>
        Task.FromResult(StoreOrders.FirstOrDefault(o => o.DeviceId == deviceId && o.Link == link));

    public Task<IReadOnlyList<StoreOrder>> ListOpenAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StoreOrder>>(StoreOrders.Where(o => o.DeviceId == deviceId && o.IsOpen).ToList());

    public Task<IReadOnlyList<StoreOrder>> ListClosedSinceAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StoreOrder>>(StoreOrders.Where(o => o.DeviceId == deviceId && o.ClosedAt >= fromUtc).ToList());

    public Task<IReadOnlyList<StoreOrder>> ListToForgetAsync(Guid deviceId, DateTimeOffset closedBeforeUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StoreOrder>>(StoreOrders.Where(o => o.DeviceId == deviceId && o.ErasedAt is null && o.ClosedAt <= closedBeforeUtc).ToList());

    Task<int> IStoreOrderRepository.LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken) =>
        Task.FromResult(StoreOrders.Where(o => o.DeviceId == deviceId && o.PlacedAt >= fromUtc).Select(o => o.Number).DefaultIfEmpty(0).Max());

    public void Add(StoreOrder order) => Stage(() => StoreOrders.Add(order));

    Task IStoreOrderRepository.RemoveClosedBeforeAsync(Guid deviceId, DateTimeOffset beforeUtc, CancellationToken cancellationToken)
    {
        Stage(() => StoreOrders.RemoveAll(o => o.DeviceId == deviceId && o.ClosedAt < beforeUtc));
        return Task.CompletedTask;
    }
}
