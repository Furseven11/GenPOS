using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.Application.Tests;

/// <summary>Carinderia and restaurant parts of the fake store (Sprint 08e).</summary>
internal sealed partial class FakeStore : IFoodSettingsRepository, IMenuAvailabilityRepository
{
    public FoodSettings FoodSettingsValue { get; set; } = FoodSettings.Default;

    public List<MenuAvailability> MenuAvailability { get; } = [];

    Task<FoodSettings> IFoodSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(FoodSettingsValue);

    Task IFoodSettingsRepository.SaveAsync(Guid tenantId, FoodSettings settings, Guid? changedBy, CancellationToken cancellationToken)
    {
        Stage(() => FoodSettingsValue = settings);
        return Task.CompletedTask;
    }

    Task<MenuAvailability?> IMenuAvailabilityRepository.GetAsync(Guid branchId, Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(MenuAvailability.FirstOrDefault(a => a.BranchId == branchId && a.ProductId == productId));

    Task<IReadOnlySet<Guid>> IMenuAvailabilityRepository.ListSoldOutAsync(Guid branchId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(MenuAvailability.Where(a => a.BranchId == branchId && !a.Available).Select(a => a.ProductId).ToHashSet());

    public void Add(MenuAvailability availability) => Stage(() => MenuAvailability.Add(availability));
}
