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

    /// <summary>Append-only history of ticks (Sprint 08e Step 4).</summary>
    void AddChange(MenuAvailabilityChange change);

    /// <summary>The store's ticks in a period, oldest first.</summary>
    Task<IReadOnlyList<MenuAvailabilityChange>> ListChangesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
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

    /// <summary>The open orders' labels by id (closed ones included), for reports.</summary>
    Task<IReadOnlyDictionary<Guid, string>> OrderLabelsAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken = default);
}

public interface IKitchenTicketRepository
{
    /// <summary>Highest ticket number the device used at or after <paramref name="fromUtc"/> (0 = none), staged ones included.</summary>
    Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<KitchenTicket>> ListForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>The store's CANCEL tickets in a period, oldest first (kitchen cancels report).</summary>
    Task<IReadOnlyList<KitchenTicket>> ListCancelsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    void Add(KitchenTicket ticket);
}
