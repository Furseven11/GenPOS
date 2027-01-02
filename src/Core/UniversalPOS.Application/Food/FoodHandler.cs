using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Food;

/// <summary>
/// Carinderia and restaurant settings (Sprint 08e): food service on/off, default order type, take-out container charge,
/// add-on groups and set-meal choices, and Today's menu (menu items ticked available or sold out at this store).
/// </summary>
public sealed class FoodHandler(
    IAuthorizationService authorization,
    IFoodSettingsRepository settings,
    Licensing.LicenceGate licences,
    IMenuAvailabilityRepository availability,
    IProductRepository products,
    ICategoryRepository categories,
    IUnitRepository units,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    ITaxRepository taxes,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    Catalog.BusinessAreas areas,
    IClock clock)
{
    public const int MaxMenuItems = 1000;

    /// <summary>SKU of the built-in service charge product (Sprint 08e Step 3).</summary>
    public const string ServiceChargeSku = "SVCCHG";

    public async Task<FoodSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return await licences.FoodAsync(settings, actor.TenantId, cancellationToken);
    }

    public async Task SaveSettingsAsync(SaveFoodSettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, command.ApprovalId, cancellationToken);
        var s = command.Settings ?? throw new ValidationException("Settings are missing.");
        Rule(s.Validate);
        var named = s.AddOnGroups.SelectMany(g => g.Options).Where(o => o.ProductId is not null).Select(o => o.ProductId!.Value).ToHashSet();
        if (s.ContainerProductId is { } container)
        {
            named.Add(container);
        }

        var found = (await products.ListByIdsAsync(named, cancellationToken)).Where(p => p.TenantId == actor.TenantId).ToDictionary(p => p.Id);
        foreach (var id in named.Where(id => !found.ContainsKey(id)))
        {
            throw new ValidationException($"A product in the food settings was not found ({id}).");
        }

        var categoryIds = (await categories.ListAsync(actor.TenantId, cancellationToken)).Select(c => c.Id).ToHashSet();
        if (s.AddOnGroups.SelectMany(g => g.CategoryIds).Any(c => !categoryIds.Contains(c)))
        {
            throw new ValidationException("A category in an add-on group was not found.");
        }

        var groupItems = s.AddOnGroups.SelectMany(g => g.ProductIds).ToHashSet();
        var items = (await products.ListByIdsAsync(groupItems, cancellationToken)).Where(p => p.TenantId == actor.TenantId).Select(p => p.Id).ToHashSet();
        if (groupItems.Any(id => !items.Contains(id)))
        {
            throw new ValidationException("A menu item in an add-on group was not found.");
        }

        var priced = s.ChannelList.SelectMany(c => c.PriceList).Select(p => p.ProductId).ToHashSet();
        var pricedFound = (await products.ListByIdsAsync(priced, cancellationToken)).Where(p => p.TenantId == actor.TenantId).Select(p => p.Id).ToHashSet();
        if (priced.Any(id => !pricedFound.Contains(id)))
        {
            throw new ValidationException("An item priced on a delivery channel was not found.");
        }

        var before = await settings.GetAsync(actor.TenantId, cancellationToken);

        // The service charge product is the app's own: created the first time the charge is switched on, kept afterwards.
        Product? created = null;
        var serviceProductId = before.ServiceChargeProductId;
        if (s.ServiceChargePercent > 0)
        {
            var id = serviceProductId ?? Catalog.SeedIds.For(actor.TenantId, "product:service-charge");
            var existing = await products.GetAsync(id, cancellationToken) ?? await products.GetBySkuAsync(actor.TenantId, ServiceChargeSku, cancellationToken);
            if (existing is null)
            {
                created = await NewServiceChargeProductAsync(actor, id, cancellationToken);
                serviceProductId = created.Id;
            }
            else if (!existing.IsActive || existing.TenantId != actor.TenantId)
            {
                throw new ValidationException($"The {ServiceChargeSku} \"Service charge\" product must be active (Products screen).");
            }
            else
            {
                serviceProductId = existing.Id;
            }
        }

        // Once the store answered "What does this store sell?", that answer decides; the switch here stays as it was.
        var enabled = await licences.ChosenModulesAsync(actor.TenantId, cancellationToken) is null ? s.Enabled : before.Enabled;
        s = s with { ServiceChargeProductId = serviceProductId, Enabled = enabled };
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (created is not null)
            {
                products.Add(created);
                await outbox.EnqueueAsync(Catalog.CatalogEvents.ProductCreated, "product", created.Id, Catalog.CatalogPayloads.Product(created), ct);
                await auditLog.AppendAsync(new AuditEntry("product.created", "product", created.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                    actor.UserId, null, AuditJson.Of(new { created.Sku, created.Name, builtIn = "food" })), ct);
            }

            await settings.SaveAsync(actor.TenantId, s, actor.UserId, ct);
            await outbox.EnqueueAsync(FoodEvents.SettingsUpdated, "food_settings", actor.TenantId, new { actor.TenantId, Settings = s }, ct);
            await auditLog.AppendAsync(new AuditEntry("settings.food_updated", "food_settings", actor.TenantId, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, AuditJson.Of(before), AuditJson.Of(new { values = s, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>
    /// The built-in "Service charge" product (SKU SVCCHG, service type, VATable, not SC/PWD-qualified, not returnable). Its
    /// amount is worked out per sale; the owner may change its tax category if the tax practitioner says so.
    /// </summary>
    private async Task<Product> NewServiceChargeProductAsync(Actor actor, Guid id, CancellationToken ct)
    {
        var unit = (await units.ListAsync(actor.TenantId, ct)).FirstOrDefault(u => u.Code == "PC")
                   ?? throw new ValidationException("The PC unit is missing.");
        var tax = (await taxes.ListCategoriesAsync(actor.TenantId, ct)).FirstOrDefault(t => t.Code == Domain.Catalog.DefaultTaxCategories.Vat)
                  ?? throw new ValidationException("The VAT tax category is missing.");
        var now = clock.UtcNow;
        var product = Rule(() => new Product(id, actor.TenantId, ServiceChargeSku, "Service charge", "Service charge", ProductType.Service, unit.Id,
            tax.Id, null, null, false, now, actor.UserId));
        product.SetComplianceFlags(false, false, false, now);
        return product;
    }

    /// <summary>Products named in the settings (container, add-on choices, menu items), for the settings screen.</summary>
    public async Task<IReadOnlyList<FoodProductRef>> ProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await products.ListByIdsAsync(productIds, cancellationToken))
            .Where(p => p.TenantId == actor.TenantId)
            .Select(p => new FoodProductRef(p.Id, p.Sku, p.Name))
            .ToList();
    }

    /// <summary>A product by SKU, barcode or exact name, for picking add-on choices and the container on the settings screen.</summary>
    public async Task<FoodProductRef?> FindProductAsync(string text, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var code = text.Trim();
        var p = await products.GetBySkuAsync(actor.TenantId, code.ToUpperInvariant(), cancellationToken)
                ?? await products.FindByBarcodeAsync(actor.TenantId, code.ToUpperInvariant(), cancellationToken);
        if (p?.IsSoldAt(actor.BranchId) == false)
        {
            return null;
        }

        if (p is null)
        {
            var hits = await products.SearchAsync(new ProductSearch(actor.TenantId, code, null, false, 5, Branch: actor.BranchId), cancellationToken);
            p = hits.FirstOrDefault(h => string.Equals(h.Name, code, StringComparison.OrdinalIgnoreCase)) ?? (hits.Count == 1 ? hits[0] : null);
        }

        return p is null ? null : new FoodProductRef(p.Id, p.Sku, p.Name);
    }

    /// <summary>The menu items with their price and whether they are available today at this store, by category and name.</summary>
    public async Task<IReadOnlyList<MenuItemRow>> ListMenuAsync(string? text = null, CancellationToken cancellationToken = default,
        BusinessArea? area = null)
    {
        var actor = authorization.RequireSignedIn();
        var menu = await products.SearchAsync(new ProductSearch(actor.TenantId, text, null, false, MaxMenuItems, ProductType.Menu,
            Area: await areas.FilterAsync(actor.TenantId, area, cancellationToken), Branch: actor.BranchId), cancellationToken);
        if (menu.Count == 0)
        {
            return [];
        }

        var soldOut = await availability.ListSoldOutAsync(actor.BranchId, cancellationToken);
        var categoryNames = (await categories.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        var lists = await priceLists.ListAsync(actor.TenantId, cancellationToken);
        var book = new PriceBook(lists, actor.BranchId);
        var active = await areas.ActiveAsync(actor.TenantId, cancellationToken);
        var priceRows = (await prices.ListForProductsAsync(menu.Select(p => p.Id).ToList(), cancellationToken)).ToLookup(p => (p.ProductId, p.UnitId));
        var now = clock.UtcNow;
        return menu
            .Select(p => new MenuItemRow(p.Id, p.Sku, p.Name, p.CategoryId is { } c ? categoryNames.GetValueOrDefault(c) : null,
                book.Resolve(priceRows[(p.Id, p.BaseUnitId)], ServiceRules.Place(area ?? BusinessArea.Carinderia, p.Areas, active), now)?.Amount.Amount,
                unitCodes.GetValueOrDefault(p.BaseUnitId) ?? "?", !soldOut.Contains(p.Id)))
            .OrderBy(r => r.CategoryName ?? "~", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Ticks menu items available or sold out at this store. Returns how many changed.</summary>
    public async Task<int> SetAvailabilityAsync(SetMenuAvailabilityCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.FoodMenuAvailability, command.ApprovalId, cancellationToken);
        if (command.ProductIds.Count is 0 or > MaxMenuItems)
        {
            throw new ValidationException($"Choose 1 to {MaxMenuItems} menu items.");
        }

        var menu = (await products.ListByIdsAsync(command.ProductIds.Distinct().ToList(), cancellationToken))
            .Where(p => p.TenantId == actor.TenantId)
            .ToList();
        if (menu.Count != command.ProductIds.Distinct().Count())
        {
            throw new ValidationException("A menu item was not found.");
        }

        if (menu.FirstOrDefault(p => p.Type != ProductType.Menu) is { } other)
        {
            throw new ValidationException($"{other.Name} is not a menu item. Only menu items are ticked available or sold out.");
        }

        var changed = 0;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var now = clock.UtcNow;
            foreach (var p in menu)
            {
                var row = await availability.GetAsync(actor.BranchId, p.Id, ct);
                if (row is null)
                {
                    if (command.Available)
                    {
                        continue; // No row means available.
                    }

                    row = new MenuAvailability(ids.NewId(), actor.TenantId, actor.BranchId, p.Id, false, now, actor.UserId);
                    availability.Add(row);
                }
                else if (row.Available == command.Available)
                {
                    continue;
                }
                else
                {
                    row.Set(command.Available, now, actor.UserId);
                }

                changed++;
                availability.AddChange(new MenuAvailabilityChange(ids.NewId(), actor.TenantId, actor.BranchId, p.Id, command.Available, now, actor.UserId));
                await outbox.EnqueueAsync(FoodEvents.AvailabilitySet, "menu_availability", row.Id,
                    new { row.Id, row.TenantId, row.BranchId, row.ProductId, row.Available, row.ChangedAt, row.ChangedBy }, ct);
            }

            if (changed > 0)
            {
                await auditLog.AppendAsync(new AuditEntry(command.Available ? "menu.available" : "menu.sold_out", "menu_availability", actor.BranchId,
                    actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null,
                    AuditJson.Of(new { items = menu.Select(p => p.Sku), approvedBy = actor.ApprovedBy })), ct);
            }
        }, cancellationToken);
        return changed;
    }

    private static T Rule<T>(Func<T> create)
    {
        try
        {
            return create();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    private static void Rule(Action change)
    {
        try
        {
            change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
