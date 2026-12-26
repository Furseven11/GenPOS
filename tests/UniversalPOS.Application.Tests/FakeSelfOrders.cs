using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.Application.Tests;

/// <summary>Self orders of the fake store (Sprint 19).</summary>
internal sealed partial class FakeStore : ISelfOrderRepository
{
    public List<SelfOrder> SelfOrders { get; } = [];

    Task<SelfOrder?> ISelfOrderRepository.GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(SelfOrders.FirstOrDefault(o => o.Id == id));

    public Task<SelfOrder?> FindByRequestAsync(Guid deviceId, Guid requestId, CancellationToken cancellationToken = default) =>
        Task.FromResult(SelfOrders.FirstOrDefault(o => o.DeviceId == deviceId && o.RequestId == requestId));

    public Task<IReadOnlyList<SelfOrder>> ListWaitingAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SelfOrder>>(SelfOrders.Where(o => o.DeviceId == deviceId && o.Status == SelfOrderStatus.Waiting).ToList());

    Task<int> ISelfOrderRepository.LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken) =>
        Task.FromResult(SelfOrders.Where(o => o.DeviceId == deviceId && o.PlacedAt >= fromUtc).Select(o => o.Number).DefaultIfEmpty(0).Max());

    public void Add(SelfOrder order) => Stage(() => SelfOrders.Add(order));

    public Task RemoveClosedBeforeAsync(Guid deviceId, DateTimeOffset beforeUtc, CancellationToken cancellationToken = default)
    {
        Stage(() => SelfOrders.RemoveAll(o => o.DeviceId == deviceId && o.ClosedAt < beforeUtc));
        return Task.CompletedTask;
    }
}
