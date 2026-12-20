using UniversalPOS.Domain.Food;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface IFoodSettingsRepository
{
    Task<FoodSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, FoodSettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}

public interface IMenuAvailabilityRepository
{
    /// <summary>Tracked; also one staged in the current unit of work.</summary>
    Task<MenuAvailability?> GetAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default);

    /// <summary>The store's products that are ticked sold out.</summary>
    Task<IReadOnlySet<Guid>> ListSoldOutAsync(Guid branchId, CancellationToken cancellationToken = default);

    void Add(MenuAvailability availability);
}

public interface IOpenOrderRepository
{
    /// <summary>Tracked; also one staged in the current unit of work.</summary>
    Task<OpenOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The device's open orders, oldest first.</summary>
    Task<IReadOnlyList<OpenOrder>> ListOpenAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Highest order number the device used at or after <paramref name="fromUtc"/> (0 = none).</summary>
    Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default);

    void Add(OpenOrder order);
}

public interface IKitchenTicketRepository
{
    /// <summary>Highest ticket number the device used at or after <paramref name="fromUtc"/> (0 = none), staged ones included.</summary>
    Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<KitchenTicket>> ListForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);

    void Add(KitchenTicket ticket);
}
