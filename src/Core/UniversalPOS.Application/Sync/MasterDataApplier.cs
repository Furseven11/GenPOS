using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.EServices;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Device side of the download (Sprint 10 Step 3): applies one server record to the local catalog. Server wins: a record
/// is taken when this device has no copy or an older version; the same or a newer local version is left alone (a newer
/// one is on its way up). Never writes outbox rows, so nothing pulled is uploaded again. Returns null when done, or why
/// the record has to wait (it is kept and tried again on the next download); a returned reason never leaves anything
/// half-changed. A broken rule throws <see cref="DomainException"/> and the caller rolls the transaction back.
/// </summary>
public sealed class MasterDataApplier(
    IUnitRepository units,
    ICategoryRepository categories,
    IBrandRepository brands,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IProductRepository products,
    ICustomerRepository customers,
    ISupplierRepository suppliers,
    IBranchRepository branches,
    IRoleRepository roles,
    IUserRepository users,
    IAppSettingsRepository settings,
    IPriceBreakRepository priceBreaks,
    IUnusedRecords unused,
    IServiceSettingsRepository serviceSettings,
    Devices.CounterSettingsSync counterSettings,
    Inventory.StockTransferApplier transfers,
    Gadgets.GadgetApplier gadgets)
{
    /// <summary>
    /// Prices of one service (docs/SPRINT-39.md). Their own kinds: an app from before would take the list for the first prices, and it skips what it doesn't know.
    /// </summary>
    public const string ServicePriceList = "service_price_list";
    public const string ServicePrice = "service_price";

    private const int MaxPinResets = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<string?> ApplyAsync(Guid tenantId, SyncChangeDto change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var p = change.Payload;
        if (p.ValueKind != JsonValueKind.Object || (Id(p, "tenantId") is { } t && t != tenantId))
        {
            return "The record is not for this business.";
        }

        if (Gadgets.GadgetEvents.Shared.Contains(change.Kind))
        {
            await gadgets.ApplyAsync(change, ct);
            return null;
        }

        // Deleted completely by the owner, because nothing in the cloud used it (docs/SPRINT-28.md). It goes here too, unless this device used it
        // meanwhile: then it is only switched off, and what this device uploads about it brings it back for its old records.
        if (IsDeleted(p) && Bool(p, "erased") == true && await unused.RemoveAsync(change.Kind, change.Id, ct) == UnusedRecordResult.NotHere)
        {
            return null;
        }

        var at = Time(p, "updatedAt") ?? Time(p, "createdAt") ?? DateTimeOffset.UtcNow;
        return change.Kind switch
        {
            "unit" => await UnitAsync(tenantId, change, p, at, ct),
            "category" => await CategoryAsync(tenantId, change, p, at, ct),
            "brand" => await BrandAsync(tenantId, change, p, at, ct),
            "price_list" or ServicePriceList => await PriceListAsync(tenantId, change, p, at, ct),
            "price" or ServicePrice => await PriceAsync(tenantId, change, p, ct),
            "price_breaks" => await PriceBreaksAsync(tenantId, p, ct),
            "product" => await ProductAsync(tenantId, change, p, at, ct),
            "customer" => await CustomerAsync(tenantId, change, p, at, ct),
            "supplier" => await SupplierAsync(tenantId, change, p, at, ct),
            "branch" => await BranchAsync(tenantId, change, p, at, ct),
            "role" => await RoleAsync(tenantId, change, p, at, ct),
            "user" => await UserAsync(tenantId, change, p, at, ct),
            ServiceSetupSync.Kind => await ServiceSetupAsync(tenantId, change, p, ct),
            Devices.CounterSettingsSync.Kind => await counterSettings.ApplyAsync(tenantId, change, ct),
            Inventory.StockTransferApplier.SentKind or Inventory.StockTransferApplier.EntryKind => await transfers.ApplyAsync(change, ct),
            _ => null, // a kind this app version doesn't know yet: skip it
        };
    }

    /// <summary>The e-wallet setup of the whole business (docs/SPRINT-31.md): a new version of this device's setting, never over the old one.</summary>
    private async Task<string?> ServiceSetupAsync(Guid tenantId, SyncChangeDto c, JsonElement p, CancellationToken ct)
    {
        if (await ServiceSetupSync.VersionAsync(settings, ct) >= c.RowVersion)
        {
            return null;
        }

        if (ServiceSetupSync.Read(p) is not { } setup)
        {
            return "The e-wallet setup can't be read by this version of the app. Update the app.";
        }

        setup.Validate();
        if (!ServiceSetupSync.Same(setup, await serviceSettings.GetAsync(tenantId, ct)))
        {
            await serviceSettings.SaveAsync(tenantId, setup, null, ct);
        }

        await ServiceSetupSync.SetVersionAsync(settings, c.RowVersion, ct);
        return null;
    }

    private async Task<string?> CustomerAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = await customers.GetAsync(c.Id, ct);
        if (local is not null && local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        if (local is not null && IsDeleted(p))
        {
            // The note may come without phone and address; whoever still has to pay here keeps them.
            local.ApplyRemote(local.Name, local.Phone, local.Address, local.Notes, local.CreditLimit, local.TermsDays, CustomerStatus.Inactive, c.RowVersion, at);
            return null;
        }

        var name = Text(p, "name") ?? "?";
        var limit = new Money(Decimal(p, "creditLimit"));
        var terms = NullableInt(p, "termsDays");
        var status = Enum.TryParse<CustomerStatus>(Text(p, "status"), out var st) ? st : CustomerStatus.Active;
        if (local is null)
        {
            var code = Text(p, "code") ?? string.Empty;
            if (await customers.GetByCodeAsync(tenantId, code, ct) is { } other)
            {
                return $"Customer code {code} is already used here by {other.Name}. Change one of them on its device.";
            }

            local = new Customer(c.Id, tenantId, code, name, Text(p, "phone"), Text(p, "address"), Text(p, "notes"), limit, terms, at, null);
            customers.Add(local);
        }

        local.ApplyRemote(name, Text(p, "phone"), Text(p, "address"), Text(p, "notes"), limit, terms, status, c.RowVersion, at);
        return null;
    }

    private async Task<string?> SupplierAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = await suppliers.GetAsync(c.Id, ct);
        if (local is not null && local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        if (local is not null && IsDeleted(p))
        {
            local.ApplyRemote(local.Name, local.ContactPerson, local.Phone, local.Address, local.TermsDays, local.Notes, SupplierStatus.Inactive, c.RowVersion, at);
            return null;
        }

        var name = Text(p, "name") ?? "?";
        var terms = NullableInt(p, "termsDays");
        var status = Enum.TryParse<SupplierStatus>(Text(p, "status"), out var st) ? st : SupplierStatus.Active;
        if (local is null)
        {
            var code = Text(p, "code") ?? string.Empty;
            if (await suppliers.GetByCodeAsync(tenantId, code, ct) is { } other)
            {
                return $"Supplier code {code} is already used here by {other.Name}. Change one of them on its device.";
            }

            // The TIN is encrypted with the other device's key, so it starts empty here.
            local = new Supplier(c.Id, tenantId, code, name, Text(p, "contactPerson"), Text(p, "phone"), Text(p, "address"), null, terms,
                Text(p, "notes"), at, null);
            suppliers.Add(local);
        }

        local.ApplyRemote(name, Text(p, "contactPerson"), Text(p, "phone"), Text(p, "address"), terms, Text(p, "notes"), status, c.RowVersion, at);
        return null;
    }

    private async Task<string?> BranchAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = await branches.GetAsync(c.Id, ct);
        if (local is not null && local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        var name = Text(p, "name") ?? "?";
        var status = Enum.TryParse<BranchStatus>(Text(p, "status"), out var st) ? st : BranchStatus.Active;
        if (local is null)
        {
            var code = Text(p, "code") ?? string.Empty;
            if ((await branches.ListAsync(tenantId, ct)).FirstOrDefault(b => string.Equals(b.Code, code, StringComparison.OrdinalIgnoreCase)) is { } other)
            {
                return $"Branch code {code} is already used here by {other.Name}.";
            }

            local = new Branch(c.Id, tenantId, code, name, Text(p, "address"), at, Text(p, "timeZone") ?? BusinessProfile.DefaultTimeZone);
            branches.Add(local);
        }

        local.ApplyRemote(name, Text(p, "address"), status, c.RowVersion, at);
        return null;
    }

    private async Task<string?> RoleAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var permissions = Items(p, "permissions").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
        var status = Enum.TryParse<RoleStatus>(Text(p, "status"), out var st) ? st : RoleStatus.Active;
        var name = Text(p, "name") ?? "?";
        var code = Text(p, "code") ?? string.Empty;
        var local = await roles.GetAsync(c.Id, ct);
        if (local is not null)
        {
            if (local.RowVersion < c.RowVersion)
            {
                local.ApplyRemote(name, status, permissions, c.RowVersion, at);
            }

            return null;
        }

        var all = await roles.ListAsync(tenantId, ct);
        var sameCode = all.FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase));
        if (Bool(p, "isSystem") == true && sameCode is { IsSystem: true })
        {
            // Every device seeds its own system roles: the cloud's Manager is this device's Manager.
            var aliases = await AliasesAsync(ct);
            if (aliases.TryGetValue(c.Id, out var known) && known.Version >= c.RowVersion)
            {
                return null;
            }

            sameCode.ApplyRemote(name, status, permissions, null, at);
            aliases[c.Id] = new RoleAlias(sameCode.Id, c.RowVersion);
            await settings.SetAsync(AppSettingKeys.SyncRoleAliases, JsonSerializer.Serialize(aliases, Json), ct);
            return null;
        }

        if (sameCode is not null)
        {
            return $"Role code {code} is already used here by {sameCode.Name}.";
        }

        // A built-in role stays built-in, also when it arrives before this device made its own.
        var builtIn = Bool(p, "isSystem") == true && SystemRoles.Defaults.Any(d => d.Code == code);
        var role = new Role(c.Id, tenantId, code, name, builtIn, permissions.Where(Permissions.IsKnown), at);
        role.ApplyRemote(name, status, permissions, c.RowVersion, at);
        roles.Add(role);
        return null;
    }

    private async Task<string?> UserAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = await users.GetAsync(c.Id, ct);
        var resetId = Id(p, "pinResetId");
        var resets = await PinResetsAsync(ct);
        var resetDue = resetId is { } r && !resets.Contains(r);
        var passwordResetId = Id(p, "passwordResetId");
        var passwordResetDue = passwordResetId is { } pr && !resets.Contains(pr);
        if (local is not null && local.RowVersion >= c.RowVersion && !resetDue && !passwordResetDue)
        {
            return null;
        }

        var aliases = await AliasesAsync(ct);
        var localRoles = await roles.ListAsync(tenantId, ct);
        var localBranches = (await branches.ListAsync(tenantId, ct)).Select(b => b.Id).ToHashSet();
        var branchIds = Items(p, "branches").Select(b => b.ValueKind == JsonValueKind.String && b.TryGetGuid(out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty).ToList();
        if (branchIds.FirstOrDefault(b => !localBranches.Contains(b)) is var missingBranch && missingBranch != Guid.Empty)
        {
            return "Waiting for one of the user's branches.";
        }

        var assignments = new List<(Guid RoleId, Guid? BranchId)>();
        foreach (var a in Items(p, "roles"))
        {
            if (Id(a, "roleId") is not { } roleId)
            {
                continue;
            }

            var mapped = aliases.TryGetValue(roleId, out var alias) ? alias.LocalId : roleId;
            if (localRoles.All(x => x.Id != mapped))
            {
                return "Waiting for one of the user's roles.";
            }

            assignments.Add((mapped, Id(a, "branchId")));
        }

        var status = Enum.TryParse<UserStatus>(Text(p, "status"), out var st) ? st : UserStatus.Active;
        var displayName = Text(p, "displayName") ?? "?";
        if (local is null)
        {
            var username = User.NormalizeUsername(Text(p, "username"));
            if (await users.GetByUsernameAsync(tenantId, username, ct) is { } other)
            {
                return $"Username {username} is already used here by {other.DisplayName}. Rename one of them on its device.";
            }

            // No PIN or password comes with the user: a manager sets them on this device (Users).
            local = new User(c.Id, tenantId, username, displayName, at);
            local.ApplyRemote(displayName, status, branchIds, assignments, c.RowVersion, at);
            users.Add(local);
        }
        else
        {
            if (local.RowVersion < c.RowVersion)
            {
                var ownerRole = localRoles.FirstOrDefault(x => x.IsOwner)?.Id;
                var staysOwner = status == UserStatus.Active && assignments.Any(a => a.RoleId == ownerRole);
                if (!staysOwner && IsActiveOwner(local, ownerRole)
                    && !(await users.ListAsync(tenantId, ct)).Any(u => u.Id != local.Id && IsActiveOwner(u, ownerRole) && u.PasswordHash is not null))
                {
                    return $"{local.DisplayName} is the only owner on this device; the change would leave nobody who can run it.";
                }

                local.ApplyRemote(displayName, status, branchIds, assignments, c.RowVersion, at);
            }
        }

        if (passwordResetDue && local.PasswordHash is not null)
        {
            var ownerRole = localRoles.FirstOrDefault(x => x.IsOwner)?.Id;
            if (IsActiveOwner(local, ownerRole)
                && !(await users.ListAsync(tenantId, ct)).Any(u => u.Id != local.Id && IsActiveOwner(u, ownerRole) && u.PasswordHash is not null))
            {
                return $"{local.DisplayName} is the only owner with a password on this device; change it on the device instead.";
            }

            local.ClearPassword();
        }

        if (resetDue)
        {
            local.ClearPin();
            resets.Add(resetId!.Value);
        }

        if (passwordResetDue)
        {
            resets.Add(passwordResetId!.Value);
        }

        if (resetDue || passwordResetDue)
        {
            await settings.SetAsync(AppSettingKeys.SyncPinResets, JsonSerializer.Serialize(resets.TakeLast(MaxPinResets), Json), ct);
        }

        return null;
    }

    private static bool IsActiveOwner(User u, Guid? ownerRole) => u.IsActive && u.RoleAssignments.Any(a => a.RoleId == ownerRole);

    private async Task<Dictionary<Guid, RoleAlias>> AliasesAsync(CancellationToken ct) =>
        await settings.GetAsync(AppSettingKeys.SyncRoleAliases, ct) is { Length: > 0 } json
            ? JsonSerializer.Deserialize<Dictionary<Guid, RoleAlias>>(json, Json) ?? []
            : [];

    private async Task<List<Guid>> PinResetsAsync(CancellationToken ct) =>
        await settings.GetAsync(AppSettingKeys.SyncPinResets, ct) is { Length: > 0 } json
            ? JsonSerializer.Deserialize<List<Guid>>(json, Json) ?? []
            : [];

    private sealed record RoleAlias(Guid LocalId, long Version);

    private async Task<string?> UnitAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = (await units.ListAsync(tenantId, ct)).FirstOrDefault(u => u.Id == c.Id);
        if (local is null)
        {
            local = new UnitOfMeasure(c.Id, tenantId, Text(p, "code") ?? "?", Text(p, "name") ?? "?", Int(p, "decimalPlaces"), at);
            units.Add(local);
        }
        else if (local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        local.ApplyRemote(Text(p, "name") ?? local.Name, Int(p, "decimalPlaces"), Bool(p, "isActive") ?? true, c.RowVersion, at);
        return null;
    }

    private async Task<string?> CategoryAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var all = await categories.ListAsync(tenantId, ct);
        var local = all.FirstOrDefault(x => x.Id == c.Id);
        if (local is not null && local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        Category? parent = null;
        if (Id(p, "parentId") is { } parentId && (parent = all.FirstOrDefault(x => x.Id == parentId)) is null)
        {
            return "Waiting for its parent category.";
        }

        var name = Text(p, "name") ?? "?";
        if (local is null)
        {
            local = new Category(c.Id, tenantId, name, parent, at);
            categories.Add(local);
        }

        local.ApplyRemote(name, parent, Bool(p, "isActive") ?? true, c.RowVersion, at, p.TryGetProperty("warrantyMonths", out _), Warranty(p),
            Enum.TryParse<BusinessArea>(Text(p, "areas"), out var areas) ? areas : null);
        return null;
    }

    private static WarrantyTerms? Warranty(JsonElement p) => WarrantyTerms.From(NullableInt(p, "warrantyReplaceDays"), NullableInt(p, "warrantyMonths"),
        Enum.TryParse<WarrantyBy>(Text(p, "warrantyBy"), out var by) ? by : null);

    private async Task<string?> BrandAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = (await brands.ListAsync(tenantId, ct)).FirstOrDefault(x => x.Id == c.Id);
        var name = Text(p, "name") ?? "?";
        if (local is null)
        {
            local = new Brand(c.Id, tenantId, name, at);
            brands.Add(local);
        }
        else if (local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        local.ApplyRemote(name, Bool(p, "isActive") ?? true, c.RowVersion, at);
        return null;
    }

    private async Task<string?> PriceListAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        // Price lists never change after they are made; ids are the same on every device (SeedIds).
        if ((await priceLists.ListAsync(tenantId, ct)).Any(x => x.Id == c.Id))
        {
            return null;
        }

        priceLists.Add(new PriceList(c.Id, tenantId, Text(p, "code") ?? PriceList.DefaultCode, Text(p, "name") ?? "Prices", Id(p, "branchId"), at,
            area: Enum.TryParse<BusinessArea>(Text(p, "area"), out var area) ? area : BusinessArea.None));
        return null;
    }

    private async Task<string?> PriceAsync(Guid tenantId, SyncChangeDto c, JsonElement p, CancellationToken ct)
    {
        if (Id(p, "productId") is not { } productId || Id(p, "priceListId") is not { } listId || Id(p, "unitId") is not { } unitId)
        {
            return "The price does not say which product, unit and price list it is for.";
        }

        if ((await prices.ListForProductsAsync([productId], ct)).Any(x => x.Id == c.Id))
        {
            return null; // prices are append-only: a new price is a new row
        }

        if (await products.GetAsync(productId, ct) is null)
        {
            return "Waiting for its product.";
        }

        if ((await priceLists.ListAsync(tenantId, ct)).All(x => x.Id != listId))
        {
            return "Waiting for its price list.";
        }

        var amount = Bool(p, "usesDefault") == true || p.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Null
            ? (Money?)null
            : new Money(Decimal(p, "amount"));
        var created = Time(p, "createdAt") ?? DateTimeOffset.UtcNow;
        prices.Add(new ProductPrice(c.Id, tenantId, listId, productId, unitId, amount, Time(p, "effectiveFrom") ?? created, created, Id(p, "createdBy")));
        return null;
    }

    /// <summary>One change of a product's quantity prices (docs/SPRINT-20.md). Append-only like prices.</summary>
    private async Task<string?> PriceBreaksAsync(Guid tenantId, JsonElement p, CancellationToken ct)
    {
        if (Id(p, "productId") is not { } productId || Id(p, "priceListId") is not { } listId || Id(p, "unitId") is not { } unitId)
        {
            return "The quantity prices do not say which product, unit and price list they are for.";
        }

        if (await products.GetAsync(productId, ct) is null)
        {
            return "Waiting for its product.";
        }

        if ((await priceLists.ListAsync(tenantId, ct)).All(x => x.Id != listId))
        {
            return "Waiting for its price list.";
        }

        var known = (await priceBreaks.ListForProductsAsync([productId], ct)).Select(x => x.Id).ToHashSet();
        foreach (var row in Items(p, "rows"))
        {
            if (Id(row, "id") is not { } id)
            {
                continue;
            }

            var bundle = row.TryGetProperty("bundleTotal", out var total) && total.ValueKind == JsonValueKind.Number ? new Money(total.GetDecimal()) : (Money?)null;
            if (!known.Add(id))
            {
                // A version before 0.51.0 read this same record without its bundle price (docs/SPRINT-50.md).
                if (bundle is { } missed)
                {
                    (await priceBreaks.GetAsync(id, ct))?.TakeBundleTotal(missed);
                }

                continue;
            }

            var created = Time(row, "createdAt") ?? DateTimeOffset.UtcNow;
            var price = row.TryGetProperty("price", out var amount) && amount.ValueKind == JsonValueKind.Number ? new Money(amount.GetDecimal()) : (Money?)null;
            priceBreaks.Add(new Domain.Sales.PriceBreak(id, tenantId, listId, productId, unitId, new Quantity(Decimal(row, "minQuantity")), price,
                Time(row, "effectiveFrom") ?? created, created, Id(row, "createdBy"), bundle));
        }

        return null;
    }

    private async Task<string?> ProductAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = await products.GetAsync(c.Id, ct);
        if (local is not null && local.RowVersion >= c.RowVersion)
        {
            // Only the portal chooses the branches (docs/SPRINT-44.md). An older version of the app read this same record without them.
            if (Catalog.ProductPayload.SoldAt(p) is { } branches)
            {
                local.TakeSoldAt(branches);
            }

            return null;
        }

        if (Catalog.ProductPayload.Read(p) is not { } remote)
        {
            return "The product record is incomplete.";
        }

        var (type, baseUnit, taxCategory, packs, codes) = (remote.Type, remote.BaseUnitId, remote.TaxCategoryId, remote.Units, remote.Barcodes);

        // Everything it points to must be here first (it usually is: those records come earlier in the download).
        var unitIds = (await units.ListAsync(tenantId, ct)).Select(u => u.Id).ToHashSet();
        if (!unitIds.Contains(baseUnit) || packs.Any(u => !unitIds.Contains(u.UnitId)))
        {
            return "Waiting for one of its units.";
        }

        if ((await taxes.ListCategoriesAsync(tenantId, ct)).All(x => x.Id != taxCategory))
        {
            return "Its tax category is not on this device.";
        }

        if (remote.CategoryId is { } cat && (await categories.ListAsync(tenantId, ct)).All(x => x.Id != cat))
        {
            return "Waiting for its category.";
        }

        if (remote.BrandId is { } brand && (await brands.ListAsync(tenantId, ct)).All(x => x.Id != brand))
        {
            return "Waiting for its brand.";
        }

        var sku = CatalogText.Sku(remote.Sku);
        if (await products.GetBySkuAsync(tenantId, sku, ct) is { } bySku && bySku.Id != c.Id)
        {
            return $"SKU {sku} is already used by {bySku.Name} on this device. Change one of them on the portal.";
        }

        foreach (var (code, _) in codes)
        {
            var normalized = BarcodeRules.Normalize(code);
            if (await products.FindByBarcodeAsync(tenantId, normalized, ct) is { } byCode && byCode.Id != c.Id)
            {
                return $"Barcode {normalized} is already used by {byCode.Name} on this device. Change one of them on the portal.";
            }
        }

        if (local is null)
        {
            local = new Product(c.Id, tenantId, sku, remote.Name, remote.ReceiptName, type, baseUnit, taxCategory, remote.CategoryId, remote.BrandId,
                remote.AllowPriceOverride, Time(p, "createdAt") ?? at);
            local.ApplyRemote(remote, c.RowVersion, at);
            products.Add(local);
        }
        else
        {
            local.ApplyRemote(remote, c.RowVersion, at);
        }

        return null;
    }

    /// <summary>The owner deleted it on the portal; what comes is the note that stays in its place.</summary>
    internal static bool IsDeleted(JsonElement p) => p.ValueKind == JsonValueKind.Object && Text(p, "deletedAt") is not null;

    private static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Guid? Id(JsonElement root, string name) =>
        Text(root, name) is { } t && Guid.TryParse(t, out var g) && g != Guid.Empty ? g : null;

    private static bool? Bool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static int Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static int? NullableInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static decimal Decimal(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;

    private static DateTimeOffset? Time(JsonElement root, string name) =>
        Text(root, name) is { } t && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToUniversalTime()
            : null;
}
