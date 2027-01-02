using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>QR orders this counter received (docs/SPRINT-48.md). They stay on the device.</summary>
public interface IStoreOrderRepository
{
    Task<StoreOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<StoreOrder?> FindByRequestAsync(Guid deviceId, Guid requestId, CancellationToken cancellationToken = default);

    Task<StoreOrder?> FindByLinkAsync(Guid deviceId, string link, CancellationToken cancellationToken = default);

    /// <summary>New and held orders.</summary>
    Task<IReadOnlyList<StoreOrder>> ListOpenAsync(Guid deviceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoreOrder>> ListClosedSinceAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default);

    /// <summary>Ended orders that still know the customer.</summary>
    Task<IReadOnlyList<StoreOrder>> ListToForgetAsync(Guid deviceId, DateTimeOffset closedBeforeUtc, CancellationToken cancellationToken = default);

    Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default);

    void Add(StoreOrder order);

    Task RemoveClosedBeforeAsync(Guid deviceId, DateTimeOffset beforeUtc, CancellationToken cancellationToken = default);
}
