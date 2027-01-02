using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Food;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class FoodSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : IFoodSettingsRepository
{
    internal const string Key = "food";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<FoodSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? FoodSettings.Default
            : JsonSerializer.Deserialize<FoodSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt food settings.");
    }

    public async Task SaveAsync(Guid tenantId, FoodSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var saved = await db.BusinessSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Key == Key)
            .Select(s => (int?)s.Version)
            .MaxAsync(cancellationToken) ?? 0;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).Select(s => s.Version).DefaultIfEmpty(0).Max();
        var now = clock.UtcNow;
        db.BusinessSettings.Add(new BusinessSettingRecord
        {
            Id = ids.NewId(),
            TenantId = tenantId,
            Key = Key,
            Value = JsonSerializer.Serialize(settings, Json),
            Version = Math.Max(saved, staged) + 1,
            EffectiveFrom = now,
            CreatedAt = now,
            CreatedBy = changedBy,
        });
    }
}

internal sealed class MenuAvailabilityRepository(LocalDbContext db) : IMenuAvailabilityRepository
{
    public async Task<MenuAvailability?> GetAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default) =>
        db.MenuAvailability.Local.FirstOrDefault(a => a.BranchId == branchId && a.ProductId == productId)
        ?? await db.MenuAvailability.FirstOrDefaultAsync(a => a.BranchId == branchId && a.ProductId == productId, cancellationToken);

    public async Task<IReadOnlySet<Guid>> ListSoldOutAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        (await db.MenuAvailability.AsNoTracking().Where(a => a.BranchId == branchId && !a.Available).Select(a => a.ProductId)
            .ToListAsync(cancellationToken)).ToHashSet();

    public void Add(MenuAvailability availability) => db.MenuAvailability.Add(availability);

    public void AddChange(MenuAvailabilityChange change) => db.MenuAvailabilityChanges.Add(change);

    public async Task<IReadOnlyList<MenuAvailabilityChange>> ListChangesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.MenuAvailabilityChanges.AsNoTracking().Where(c => c.BranchId == branchId && c.ChangedAt >= fromUtc && c.ChangedAt < toUtc)
            .OrderBy(c => c.ChangedAt).ToListAsync(cancellationToken);
}

internal sealed class OpenOrderRepository(LocalDbContext db) : IOpenOrderRepository
{
    public async Task<OpenOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.OpenOrders.Local.FirstOrDefault(o => o.Id == id) ?? await db.OpenOrders.FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

    public async Task<IReadOnlyList<OpenOrder>> ListOpenAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var rows = await db.OpenOrders.AsNoTracking().Where(o => o.DeviceId == deviceId && o.Status == OpenOrderStatus.Open).ToListAsync(cancellationToken);
        return rows.OrderBy(o => o.OpenedAt).ThenBy(o => o.Number).ToList();
    }

    public async Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default)
    {
        var saved = await db.OpenOrders.AsNoTracking().Where(o => o.DeviceId == deviceId && o.OpenedAt >= fromUtc)
            .Select(o => (int?)o.Number).MaxAsync(cancellationToken) ?? 0;
        var staged = db.OpenOrders.Local.Where(o => o.DeviceId == deviceId && o.OpenedAt >= fromUtc).Select(o => o.Number).DefaultIfEmpty(0).Max();
        return Math.Max(saved, staged);
    }

    public async Task<OpenOrder?> GetBySaleAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        db.OpenOrders.Local.FirstOrDefault(o => o.SaleId == saleId) ?? await db.OpenOrders.FirstOrDefaultAsync(o => o.SaleId == saleId, cancellationToken);

    public async Task<IReadOnlyList<OpenOrder>> ListFastAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) =>
        await db.OpenOrders.AsNoTracking().Where(o => o.DeviceId == deviceId && o.OpenedAt >= fromUtc && o.Code != null)
            .OrderBy(o => o.OpenedAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OpenOrder>> ListFastForBranchAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.OpenOrders.AsNoTracking().Where(o => o.BranchId == branchId && o.OpenedAt >= fromUtc && o.OpenedAt < toUtc && o.Code != null)
            .OrderBy(o => o.OpenedAt).ToListAsync(cancellationToken);

    public void Add(OpenOrder order) => db.OpenOrders.Add(order);

    public async Task<IReadOnlyDictionary<Guid, string>> OrderLabelsAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken = default)
    {
        if (orderIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var rows = await db.OpenOrders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).ToListAsync(cancellationToken);
        return rows.ToDictionary(o => o.Id, o => o.Label);
    }
}

internal sealed class SelfOrderRepository(LocalDbContext db) : ISelfOrderRepository
{
    public Task<SelfOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default) => db.SelfOrders.FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

    public Task<SelfOrder?> FindByRequestAsync(Guid deviceId, Guid requestId, CancellationToken cancellationToken = default) =>
        db.SelfOrders.FirstOrDefaultAsync(o => o.DeviceId == deviceId && o.RequestId == requestId, cancellationToken);

    public async Task<IReadOnlyList<SelfOrder>> ListWaitingAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        await db.SelfOrders.Where(o => o.DeviceId == deviceId && o.Status == SelfOrderStatus.Waiting).ToListAsync(cancellationToken);

    public async Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) =>
        Math.Max(await db.SelfOrders.Where(o => o.DeviceId == deviceId && o.PlacedAt >= fromUtc).Select(o => (int?)o.Number).MaxAsync(cancellationToken) ?? 0,
            await db.StoreOrders.Where(o => o.DeviceId == deviceId && o.PlacedAt >= fromUtc).Select(o => (int?)o.Number).MaxAsync(cancellationToken) ?? 0);

    public void Add(SelfOrder order) => db.SelfOrders.Add(order);

    public Task RemoveClosedBeforeAsync(Guid deviceId, DateTimeOffset beforeUtc, CancellationToken cancellationToken = default) =>
        db.SelfOrders.Where(o => o.DeviceId == deviceId && o.ClosedAt != null && o.ClosedAt < beforeUtc).ExecuteDeleteAsync(cancellationToken);
}

internal sealed class RecipeRepository(LocalDbContext db) : IRecipeRepository
{
    public async Task<IReadOnlyList<Recipe>> ListForProductsAsync(Guid tenantId, IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default) =>
        await db.Recipes.AsNoTracking().Where(r => r.TenantId == tenantId && productIds.Contains(r.ProductId)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Recipe>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Recipes.AsNoTracking().Where(r => r.TenantId == tenantId).ToListAsync(cancellationToken);

    public Task<Recipe?> GetAsync(Guid tenantId, Guid productId, Guid unitId, CancellationToken cancellationToken = default) =>
        db.Recipes.FirstOrDefaultAsync(r => r.TenantId == tenantId && r.ProductId == productId && r.UnitId == unitId, cancellationToken);

    public void Add(Recipe recipe) => db.Recipes.Add(recipe);
}

internal sealed class KitchenTicketRepository(LocalDbContext db) : IKitchenTicketRepository
{
    public async Task<int> LastNumberAsync(Guid deviceId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default)
    {
        var saved = await db.KitchenTickets.AsNoTracking().Where(t => t.DeviceId == deviceId && t.CreatedAt >= fromUtc)
            .Select(t => (int?)t.Number).MaxAsync(cancellationToken) ?? 0;
        var staged = db.KitchenTickets.Local.Where(t => t.DeviceId == deviceId && t.CreatedAt >= fromUtc).Select(t => t.Number).DefaultIfEmpty(0).Max();
        return Math.Max(saved, staged);
    }

    public async Task<IReadOnlyList<KitchenTicket>> ListForOrderAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        await db.KitchenTickets.AsNoTracking().Where(t => t.OrderId == orderId).OrderBy(t => t.Number).ToListAsync(cancellationToken);

    public void Add(KitchenTicket ticket) => db.KitchenTickets.Add(ticket);

    public async Task<IReadOnlyList<KitchenTicket>> ListCancelsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.KitchenTickets.AsNoTracking()
            .Where(t => t.BranchId == branchId && t.Kind == KitchenTicketKind.Cancel && t.CreatedAt >= fromUtc && t.CreatedAt < toUtc)
            .OrderBy(t => t.CreatedAt).ToListAsync(cancellationToken);
}
