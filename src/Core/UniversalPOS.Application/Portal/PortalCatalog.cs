using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Domain.Licensing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

public sealed record PortalProductsView(IReadOnlyList<PortalProductRow> Rows, int Total, int Page, int PageSize, string? Search);

/// <summary>One price box on the edit page: a unit in one price list (all stores, or one store).</summary>
public sealed record PortalPriceCell(Guid PriceListId, string ListName, Guid? StoreId, Guid UnitId, string Unit, decimal? Amount);

public sealed record PortalProductEdit(
    Guid Id,
    long RowVersion,
    string Sku,
    string Name,
    string? ReceiptName,
    Guid? CategoryId,
    bool IsActive,
    string Type,
    IReadOnlyList<PortalNamed> Categories,
    IReadOnlyList<PortalPriceCell> Prices);

/// <summary>What the owner typed. Price keys are "listId:unitId"; an empty price for a store means "use the all-stores price".</summary>
public sealed record PortalProductSave(Guid Id, long RowVersion, string Name, string? ReceiptName, Guid? CategoryId, bool IsActive,
    IReadOnlyDictionary<string, decimal?> Prices);

public sealed class PortalCatalogException(string message) : Exception(message);

/// <summary>What the account's plan leaves out on the portal (docs/SPRINT-11.md §4).</summary>
public static class PortalPlan
{
    /// <summary>A business without an account row is not limited, like a device without a licence.</summary>
    public static bool HasCentral(AccountInfo? account) => account?.Includes(PlanFeatures.Central, DateTimeOffset.UtcNow) ?? true;

    internal static async Task EnsureCentralAsync(IAccountStore accounts, PortalActor actor, CancellationToken cancellationToken)
    {
        var account = await accounts.ForTenantAsync(actor.TenantId, cancellationToken);
        if (!HasCentral(account))
        {
            throw new PortalCatalogException(account!.IsStopped(PlanFeatures.Central)
                ? "Changing products and staff on the portal is paused by your provider for now. Change them on your device."
                : $"Changing products and staff on the portal is not in the {account!.Plan.Name} plan. Change them on your device.");
        }
    }
}

/// <summary>
/// Portal side of central management (Sprint 10 Step 3): the owner edits a product's details and prices for all stores or
/// one store. The change becomes a new version in the server's master store; devices take it on their next download
/// (server wins). Prices are never overwritten: each change is a new price from now on, like on the device.
/// </summary>
public sealed class PortalCatalogHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    public const int PageSize = 50;

    public async Task<PortalProductsView> ListAsync(PortalActor actor, string? search, int page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        page = Math.Max(1, page);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var (rows, total) = await store.ProductsAsync(actor.TenantId, text, (page - 1) * PageSize, PageSize, cancellationToken);
        return new PortalProductsView(rows, total, page, PageSize, text);
    }

    public async Task<PortalProductEdit> GetAsync(PortalActor actor, Guid productId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var found = await store.ProductAsync(actor.TenantId, productId, cancellationToken) ?? throw new PortalNotFoundException("This product is not in your business.");
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var units = await store.UnitsAsync(actor.TenantId, cancellationToken);
        var lists = await ListsAsync(actor.TenantId, cancellationToken);
        var prices = await store.PricesAsync(actor.TenantId, productId, cancellationToken);
        var now = clock.UtcNow;
        var cells = new List<PortalPriceCell>();
        foreach (var unit in UnitIds(p))
        {
            foreach (var list in lists)
            {
                var current = InForce(prices, list.Id, unit, now);
                cells.Add(new PortalPriceCell(list.Id, list.Name, list.StoreId, unit, units.GetValueOrDefault(unit, "?"), current?.Amount));
            }
        }

        return new PortalProductEdit(productId, found.RowVersion, Str(p, "sku") ?? string.Empty, Str(p, "name") ?? string.Empty, Str(p, "receiptName"),
            Id(p, "categoryId"), p["isActive"]?.GetValue<bool>() ?? true, Str(p, "type") ?? string.Empty,
            await store.CategoriesAsync(actor.TenantId, cancellationToken), cells);
    }

    public async Task SaveAsync(PortalActor actor, PortalProductSave input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var found = await store.ProductAsync(actor.TenantId, input.Id, cancellationToken) ?? throw new PortalNotFoundException("This product is not in your business.");
        if (found.RowVersion != input.RowVersion)
        {
            throw new PortalCatalogException("This product was changed on a device while you were editing. Open it again and redo your change.");
        }

        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > Product.NameMaxLength)
        {
            throw new PortalCatalogException($"Type a name of up to {Product.NameMaxLength} characters.");
        }

        var receipt = string.IsNullOrWhiteSpace(input.ReceiptName) ? null : input.ReceiptName.Trim();
        if (receipt is { Length: > Product.ReceiptNameMaxLength })
        {
            throw new PortalCatalogException($"The receipt name can have at most {Product.ReceiptNameMaxLength} characters.");
        }

        if (input.CategoryId is { } cat && (await store.CategoriesAsync(actor.TenantId, cancellationToken)).All(c => c.Id != cat))
        {
            throw new PortalCatalogException("Choose one of your categories.");
        }

        var now = clock.UtcNow;
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var units = UnitIds(p).ToHashSet();
        var lists = await ListsAsync(actor.TenantId, cancellationToken);
        var prices = await store.PricesAsync(actor.TenantId, input.Id, cancellationToken);
        var existingLists = (await store.PriceListsAsync(actor.TenantId, cancellationToken)).Select(l => l.Id).ToHashSet();
        var writes = new List<PortalMasterWrite>();
        var changes = new List<string>();

        var oldName = Str(p, "name");
        var detailsChanged = oldName != name || Str(p, "receiptName") != (receipt ?? Default(name)) || Id(p, "categoryId") != input.CategoryId
                             || (p["isActive"]?.GetValue<bool>() ?? true) != input.IsActive;
        if (detailsChanged)
        {
            var version = found.RowVersion + 1;
            p["name"] = name;
            p["receiptName"] = receipt ?? Default(name);
            p["categoryId"] = input.CategoryId?.ToString();
            p["isActive"] = input.IsActive;
            p["rowVersion"] = version;
            p["updatedAt"] = now.ToString("O", CultureInfo.InvariantCulture);
            writes.Add(new PortalMasterWrite("product", input.Id, null, found.RowVersion, version, p.ToJsonString()));
            changes.Add(oldName == name ? "details" : $"name '{oldName}' to '{name}'");
        }

        foreach (var (key, amount) in input.Prices)
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !Guid.TryParse(parts[0], out var listId) || !Guid.TryParse(parts[1], out var unitId)
                || !units.Contains(unitId) || lists.FirstOrDefault(l => l.Id == listId) is not { } list)
            {
                continue;
            }

            if (amount is < 0 or > 99_999_999m)
            {
                throw new PortalCatalogException("Prices must be between 0 and 99,999,999.");
            }

            if (list.StoreId is null && amount is null)
            {
                continue; // the all-stores price can't be removed, only changed
            }

            var current = InForce(prices, listId, unitId, now);
            if (current?.Amount == amount || (current is null && amount is null))
            {
                continue;
            }

            if (!existingLists.Contains(listId))
            {
                writes.Add(new PortalMasterWrite("price_list", listId, null, 0, 1, JsonSerializer.Serialize(new
                {
                    id = listId, tenantId = actor.TenantId, code = list.Code, name = list.Name, branchId = list.StoreId,
                })));
                existingLists.Add(listId);
            }

            var priceId = Guid.CreateVersion7();
            writes.Add(new PortalMasterWrite("price", priceId, input.Id, 0, 1, JsonSerializer.Serialize(new
            {
                id = priceId, tenantId = actor.TenantId, priceListId = listId, productId = input.Id, unitId, amount, usesDefault = amount is null,
                effectiveFrom = now, createdAt = now, createdBy = (Guid?)null,
            })));
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"{list.Name} price {(amount is null ? "uses all-stores" : amount.Value.ToString("0.00", CultureInfo.InvariantCulture))}"));
        }

        if (writes.Count == 0)
        {
            return;
        }

        if (!await store.SaveAsync(actor.TenantId, actor.UserId, writes, now, cancellationToken))
        {
            throw new PortalCatalogException("This product was changed on a device while you were editing. Open it again and redo your change.");
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "product.edited",
            $"{Str(p, "sku")} {name}: {string.Join("; ", changes)}", cancellationToken);
    }

    private sealed record ListInfo(Guid Id, string Code, string Name, Guid? StoreId);

    /// <summary>The all-stores list and one list per store (made when first used, with the same ids the devices use).</summary>
    private async Task<IReadOnlyList<ListInfo>> ListsAsync(Guid tenantId, CancellationToken ct)
    {
        var stores = await queries.StoresAsync(tenantId, ct);
        var lists = new List<ListInfo> { new(SeedIds.For(tenantId, "price-list:default"), PriceList.DefaultCode, "All stores", null) };
        foreach (var s in stores)
        {
            var name = $"{s.Name} prices";
            lists.Add(new ListInfo(SeedIds.For(tenantId, "price-list:branch:" + s.Id.ToString("N")), "S-" + s.Id.ToString("N")[..8].ToUpperInvariant(),
                name.Length <= 100 ? name : name[..100], s.Id));
        }

        return lists;
    }

    private static PortalPrice? InForce(IReadOnlyList<PortalPrice> prices, Guid listId, Guid unitId, DateTimeOffset at) =>
        prices.Where(p => p.PriceListId == listId && p.UnitId == unitId && p.EffectiveFrom <= at)
            .OrderByDescending(p => p.EffectiveFrom).ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).FirstOrDefault();

    private static IEnumerable<Guid> UnitIds(JsonObject p)
    {
        var baseUnit = Id(p, "baseUnitId");
        if (baseUnit is { } b)
        {
            yield return b;
        }

        if (p["units"] is JsonArray packs)
        {
            foreach (var u in packs.OfType<JsonObject>())
            {
                if (Id(u, "unitId") is { } id && id != baseUnit)
                {
                    yield return id;
                }
            }
        }
    }

    private static string Default(string name) => name.Length <= Product.ReceiptNameMaxLength ? name : name[..Product.ReceiptNameMaxLength].TrimEnd();

    private static string? Str(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static Guid? Id(JsonObject o, string name) => Str(o, name) is { } s && Guid.TryParse(s, out var g) && g != Guid.Empty ? g : null;
}
