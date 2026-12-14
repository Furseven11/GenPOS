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
