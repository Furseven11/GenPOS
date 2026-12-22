using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.Application.Tests;

/// <summary>Carinderia and restaurant parts of the fake store (Sprint 08e).</summary>
internal sealed partial class FakeStore : IFoodSettingsRepository, IMenuAvailabilityRepository, IOpenOrderRepository, IKitchenTicketRepository, IRecipeRepository
{
    public List<Recipe> Recipes { get; } = [];

    Task<IReadOnlyList<Recipe>> IRecipeRepository.ListForProductsAsync(Guid tenantId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Recipe>>(Recipes.Where(r => productIds.Contains(r.ProductId)).ToList());

    Task<IReadOnlyList<Recipe>> IRecipeRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Recipe>>(Recipes.ToList());

    Task<Recipe?> IRecipeRepository.GetAsync(Guid tenantId, Guid productId, Guid unitId, CancellationToken cancellationToken) =>
        Task.FromResult(Recipes.FirstOrDefault(r => r.ProductId == productId && r.UnitId == unitId));

    public void Add(Recipe recipe) => Stage(() => Recipes.Add(recipe));

    Task<OpenOrder?> IOpenOrderRepository.GetBySaleAsync(Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult(OpenOrders.FirstOrDefault(o => o.SaleId == saleId));

    Task<IReadOnlyList<OpenOrder>> IOpenOrderRepository.ListFastAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OpenOrder>>(OpenOrders.Where(o => o.DeviceId == deviceId && o.OpenedAt >= fromUtc && o.Code is not null).ToList());

    Task<IReadOnlyList<OpenOrder>> IOpenOrderRepository.ListFastForBranchAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OpenOrder>>(OpenOrders.Where(o => o.BranchId == branchId && o.OpenedAt >= fromUtc && o.OpenedAt < toUtc && o.Code is not null).ToList());


    public List<OpenOrder> OpenOrders { get; } = [];

    public List<KitchenTicket> KitchenTickets { get; } = [];

    Task<OpenOrder?> IOpenOrderRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(OpenOrders.FirstOrDefault(o => o.Id == id));

    Task<IReadOnlyList<OpenOrder>> IOpenOrderRepository.ListOpenAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OpenOrder>>(OpenOrders.Where(o => o.DeviceId == deviceId && o.IsOpen).OrderBy(o => o.OpenedAt).ThenBy(o => o.Number).ToList());

    Task<int> IOpenOrderRepository.LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken) =>
        Task.FromResult(OpenOrders.Where(o => o.DeviceId == deviceId && o.OpenedAt >= fromUtc).Select(o => o.Number).DefaultIfEmpty(0).Max());

    public void Add(OpenOrder order) => Stage(() => OpenOrders.Add(order));

    private readonly List<KitchenTicket> _stagedTickets = [];

    Task<int> IKitchenTicketRepository.LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken) =>
        Task.FromResult(KitchenTickets.Concat(_stagedTickets).Where(t => t.DeviceId == deviceId && t.CreatedAt >= fromUtc).Select(t => t.Number)
            .DefaultIfEmpty(0).Max());

    Task<IReadOnlyList<KitchenTicket>> IKitchenTicketRepository.ListForOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<KitchenTicket>>(KitchenTickets.Where(t => t.OrderId == orderId).ToList());

    public void Add(KitchenTicket ticket)
    {
        _stagedTickets.Add(ticket);
        Stage(() =>
        {
            KitchenTickets.Add(ticket);
            _stagedTickets.Remove(ticket);
        });
    }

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

    public List<MenuAvailabilityChange> MenuAvailabilityChanges { get; } = [];

    public void AddChange(MenuAvailabilityChange change) => Stage(() => MenuAvailabilityChanges.Add(change));

    Task<IReadOnlyList<MenuAvailabilityChange>> IMenuAvailabilityRepository.ListChangesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MenuAvailabilityChange>>(MenuAvailabilityChanges
            .Where(c => c.BranchId == branchId && c.ChangedAt >= fromUtc && c.ChangedAt < toUtc).OrderBy(c => c.ChangedAt).ToList());

    Task<IReadOnlyList<KitchenTicket>> IKitchenTicketRepository.ListCancelsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<KitchenTicket>>(KitchenTickets
            .Where(t => t.BranchId == branchId && t.Kind == KitchenTicketKind.Cancel && t.CreatedAt >= fromUtc && t.CreatedAt < toUtc)
            .OrderBy(t => t.CreatedAt).ToList());

    Task<IReadOnlyDictionary<Guid, string>> IOpenOrderRepository.OrderLabelsAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(OpenOrders.Where(o => orderIds.Contains(o.Id)).ToDictionary(o => o.Id, o => o.Label));
}
