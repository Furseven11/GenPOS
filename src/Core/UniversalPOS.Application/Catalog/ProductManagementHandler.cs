using System.Security.Cryptography;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Catalog;

/// <param name="Barcode">Optional first barcode for the base unit.</param>
/// <param name="Price">Optional default price of the base unit (needs prices.manage too).</param>
/// <param name="Areas">The businesses that list it; null = by its type.</param>
public sealed record CreateProductCommand(
    string Sku,
    string Name,
    string? ReceiptName,
    ProductType Type,
    Guid BaseUnitId,
    Guid TaxCategoryId,
    Guid? CategoryId,
    Guid? BrandId,
    bool AllowPriceOverride,
    string? Barcode = null,
    decimal? Price = null,
    Guid? ApprovalId = null,
    BusinessArea? Areas = null);

public sealed record UpdateProductCommand(
    Guid ProductId,
    string Name,
    string? ReceiptName,
    ProductType Type,
    Guid TaxCategoryId,
    Guid? CategoryId,
    Guid? BrandId,
    bool AllowPriceOverride,
    Guid? ApprovalId = null,
    BusinessArea? Areas = null);

public sealed record SetProductActiveCommand(Guid ProductId, bool Active, Guid? ApprovalId = null);

/// <summary>Sprint 06 product flags: SC/PWD 20 % qualified, basic necessity / prime commodity, can be returned.</summary>
public sealed record SetProductComplianceFlagsCommand(Guid ProductId, bool ScPwdQualified, bool Bnpc, bool Returnable, Guid? ApprovalId = null);

/// <summary>Serial numbers, specs and warranty (Sprint 14). No replacement days and no months = the category's warranty applies.</summary>
public sealed record SetProductGadgetCommand(Guid ProductId, SerialTracking Serials, string? Specs, int? WarrantyReplaceDays, int? WarrantyMonths,
    WarrantyBy? WarrantyBy, Guid? ApprovalId = null);

/// <summary>The businesses of the store that list this product (docs/SPRINT-15.md).</summary>
public sealed record SetProductAreasCommand(Guid ProductId, BusinessArea Areas, Guid? ApprovalId = null);

/// <summary>Lists existing products in one more business; they stay where they already are.</summary>
public sealed record AddToAreaCommand(IReadOnlyCollection<Guid> ProductIds, BusinessArea Area, Guid? ApprovalId = null);

public sealed record AddPackSizeCommand(Guid ProductId, Guid UnitId, decimal QuantityInBase, Guid? ApprovalId = null);

public sealed record RemovePackSizeCommand(Guid ProductId, Guid UnitId, Guid? ApprovalId = null);

public sealed record AddBarcodeCommand(Guid ProductId, string Code, Guid UnitId, Guid? ApprovalId = null);

public sealed record RemoveBarcodeCommand(Guid ProductId, string Code, Guid? ApprovalId = null);

/// <summary>Creates and changes products, pack sizes and barcodes (catalog.manage). Products are never deleted.</summary>
public sealed class ProductManagementHandler(
    IAuthorizationService authorization,
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories,
    IBrandRepository brands,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IStockRepository stock,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    /// <summary>In-store EAN-13 barcodes made by the app start with this GS1 "restricted circulation" prefix.</summary>
    public const int GeneratedBarcodePrefix = 20;

    public async Task<Guid> CreateAsync(CreateProductCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        if (command.Price is not null)
        {
            actor = await EnsurePricesAsync(actor, command.ApprovalId, cancellationToken);
        }

        await CheckReferencesAsync(actor.TenantId, command.TaxCategoryId, command.CategoryId, command.BrandId, cancellationToken);
        var baseUnit = (await units.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(u => u.Id == command.BaseUnitId);
        if (baseUnit is not { IsActive: true })
        {
            throw new ValidationException("Choose an active base unit.");
        }

        var now = clock.UtcNow;
        var product = Rule(() => new Product(ids.NewId(), actor.TenantId, command.Sku, command.Name, command.ReceiptName, command.Type,
            command.BaseUnitId, command.TaxCategoryId, command.CategoryId, command.BrandId, command.AllowPriceOverride, now, actor.UserId));
        if (command.Areas is { } areas)
        {
            Rule(() => product.SetAreas(areas, now));
        }

        if (await products.GetBySkuAsync(actor.TenantId, product.Sku, cancellationToken) is not null)
        {
            throw new ValidationException($"SKU {product.Sku} is already used by another product.");
        }

        if (!string.IsNullOrWhiteSpace(command.Barcode))
        {
            var code = Rule(() => product.AddBarcode(command.Barcode, product.BaseUnitId, now));
            await EnsureBarcodeFreeAsync(actor.TenantId, code, product.Id, cancellationToken);
        }

        ProductPrice? price = null;
        PriceList? newDefaultList = null;
        if (command.Price is { } amount)
        {
            var lists = await priceLists.ListAsync(actor.TenantId, cancellationToken);
            var defaultList = lists.FirstOrDefault(l => l.IsDefault);
            if (defaultList is null)
            {
                newDefaultList = new PriceList(SeedIds.For(actor.TenantId, "price-list:default"), actor.TenantId, PriceList.DefaultCode,
                    "Default prices", null, now);
                defaultList = newDefaultList;
            }

            price = Rule(() => new ProductPrice(ids.NewId(), actor.TenantId, defaultList.Id, product.Id, product.BaseUnitId,
                new Money(amount), now, now, actor.UserId));
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            products.Add(product);
            await outbox.EnqueueAsync(CatalogEvents.ProductCreated, "product", product.Id, CatalogPayloads.Product(product), ct);
            if (newDefaultList is not null)
            {
                priceLists.Add(newDefaultList);
                await outbox.EnqueueAsync(CatalogEvents.PriceListCreated, "price_list", newDefaultList.Id,
                    CatalogPayloads.PriceList(newDefaultList), ct);
            }

            if (price is not null)
            {
                prices.Add(price);
                await outbox.EnqueueAsync(CatalogEvents.PriceSet, "product_price", price.Id, CatalogPayloads.Price(price), ct);
            }

            await auditLog.AppendAsync(Audit(actor, "product.created", "product", product.Id, new
            {
                product.Sku,
                product.Name,
                Type = product.Type.ToString(),
                product.BaseUnitId,
                product.TaxCategoryId,
                Areas = product.Areas.ToString(),
                Barcodes = product.Barcodes.Select(b => b.Code),
                Price = command.Price,
            }), ct);
        }, cancellationToken);
        return product.Id;
    }

    public async Task UpdateAsync(UpdateProductCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        await CheckReferencesAsync(actor.TenantId, command.TaxCategoryId, command.CategoryId, command.BrandId, cancellationToken);
        var old = Snapshot(product);
        var before = product.Areas;
        Rule(() => product.Update(command.Name, command.ReceiptName, command.Type, command.TaxCategoryId, command.CategoryId,
            command.BrandId, command.AllowPriceOverride, clock.UtcNow));
        if (command.Areas is { } areas && areas != product.Areas)
        {
            await EnsureNoStockAsync(actor, product, before & ~areas, cancellationToken);
            Rule(() => product.SetAreas(areas, clock.UtcNow));
        }
        else
        {
            await StayWhereStockIsAsync(actor, product, before, cancellationToken);
        }

        await SaveAsync(actor, product, "product.updated", Snapshot(product), old, cancellationToken);
    }

    public async Task SetActiveAsync(SetProductActiveCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        product.SetActive(command.Active, clock.UtcNow);
        await SaveAsync(actor, product, command.Active ? "product.activated" : "product.deactivated", new { command.Active }, null,
            cancellationToken);
    }

    public async Task SetComplianceFlagsAsync(SetProductComplianceFlagsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        if (product.ScPwdQualified == command.ScPwdQualified && product.Bnpc == command.Bnpc && product.Returnable == command.Returnable)
        {
            return;
        }

        var old = new { product.ScPwdQualified, product.Bnpc, product.Returnable };
        product.SetComplianceFlags(command.ScPwdQualified, command.Bnpc, command.Returnable, clock.UtcNow);
        await SaveAsync(actor, product, "product.flags_updated", new { command.ScPwdQualified, command.Bnpc, command.Returnable }, old,
            cancellationToken);
    }

    public async Task SetGadgetAsync(SetProductGadgetCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        var warranty = Rule(() => WarrantyTerms.From(command.WarrantyReplaceDays, command.WarrantyMonths, command.WarrantyBy));
        var specs = string.IsNullOrWhiteSpace(command.Specs) ? null : command.Specs.Trim();
        if (product.SerialTracking == command.Serials && product.Specs == specs && product.Warranty == warranty)
        {
            return;
        }

        var old = new { Serials = product.SerialTracking.ToString(), product.Specs, product.WarrantyReplaceDays, product.WarrantyMonths };
        var before = product.Areas;
        Rule(() => product.SetGadgetDetails(command.Serials, specs, warranty, clock.UtcNow));
        await StayWhereStockIsAsync(actor, product, before, cancellationToken);
        await SaveAsync(actor, product, "product.gadget_updated", new { Serials = command.Serials.ToString(), specs, command.WarrantyReplaceDays,
            command.WarrantyMonths, By = command.WarrantyBy?.ToString() }, old, cancellationToken);
    }

    public async Task SetAreasAsync(SetProductAreasCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        if (product.Areas == command.Areas)
        {
            return;
        }

        var old = new { Areas = product.Areas.ToString() };
        await EnsureNoStockAsync(actor, product, product.Areas & ~command.Areas, cancellationToken);
        Rule(() => product.SetAreas(command.Areas, clock.UtcNow));
        await SaveAsync(actor, product, "product.areas_updated", new { Areas = command.Areas.ToString() }, old, cancellationToken);
    }

    /// <summary>Returns how many products were added to the business (those already in it are left alone).</summary>
    public async Task<int> AddToAreaAsync(AddToAreaCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var changed = new List<Product>();
        foreach (var id in command.ProductIds.Distinct())
        {
            var product = await LoadAsync(actor, id, cancellationToken);
            if ((product.Areas & command.Area) != command.Area)
            {
                Rule(() => product.SetAreas(product.Areas | command.Area, clock.UtcNow));
                changed.Add(product);
            }
        }

        if (changed.Count == 0)
        {
            return 0;
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            foreach (var product in changed)
            {
                await outbox.EnqueueAsync(CatalogEvents.ProductUpdated, "product", product.Id, CatalogPayloads.Product(product), ct);
                await auditLog.AppendAsync(Audit(actor, "product.areas_updated", "product", product.Id, new { Areas = product.Areas.ToString() }), ct);
            }
        }, cancellationToken);
        return changed.Count;
    }

    public async Task AddPackSizeAsync(AddPackSizeCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        var unitList = await units.ListAsync(actor.TenantId, cancellationToken);
        var unit = unitList.FirstOrDefault(u => u.Id == command.UnitId);
        if (unit is not { IsActive: true })
        {
            throw new ValidationException("Choose an active unit.");
        }

        var baseUnit = unitList.FirstOrDefault(u => u.Id == product.BaseUnitId);
        var quantity = Rule(() => new Quantity(command.QuantityInBase));
        if (baseUnit is not null && !baseUnit.Allows(quantity))
        {
            throw new ValidationException($"{baseUnit.Code} allows at most {baseUnit.DecimalPlaces} decimal places.");
        }

        var now = clock.UtcNow;
        UnitOfMeasure? made = null;
        if (baseUnit is not null)
        {
            // A second size of the same pack gets a unit of its own (docs/SPRINT-53.md).
            var pack = Rule(() => PackSizes.For(unit.Words, baseUnit.Words, quantity.Value, product.Units.Select(u => (u.UnitId, u.QuantityInBase.Value)).ToList(),
                unitList.Select(u => u.Words).ToList(), code => SeedIds.Unit(actor.TenantId, code)));
            unit = pack.IsNew ? made = Rule(() => new UnitOfMeasure(pack.Id, actor.TenantId, pack.Code, pack.Name, 0, now, actor.UserId)) : unitList.First(u => u.Id == pack.Id);
        }

        Rule(() => product.AddPackSize(unit.Id, quantity, now));
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (made is not null)
            {
                units.Add(made);
                await outbox.EnqueueAsync(CatalogEvents.UnitUpserted, "unit", made.Id, CatalogPayloads.Unit(made), ct);
            }

            await WriteAsync(actor, product, "product.pack_size_added", new { Code = unit.Label, QuantityInBase = quantity.Value }, null, ct);
        }, cancellationToken);
    }

    public async Task RemovePackSizeAsync(RemovePackSizeCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        Rule(() => product.RemovePackSize(command.UnitId, clock.UtcNow));
        await SaveAsync(actor, product, "product.pack_size_removed", new { command.UnitId }, null, cancellationToken);
    }

    /// <summary>Adds a barcode. A code already used by any product of the business is refused.</summary>
    public async Task<string> AddBarcodeAsync(AddBarcodeCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        var code = Rule(() => BarcodeRules.Normalize(command.Code));
        await EnsureBarcodeFreeAsync(actor.TenantId, code, product.Id, cancellationToken);
        Rule(() => product.AddBarcode(code, command.UnitId, clock.UtcNow));
        await SaveAsync(actor, product, "product.barcode_added", new { Code = code, command.UnitId }, null, cancellationToken);
        return code;
    }

    public async Task RemoveBarcodeAsync(RemoveBarcodeCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        Rule(() => product.RemoveBarcode(command.Code, clock.UtcNow));
        await SaveAsync(actor, product, "product.barcode_removed", new { Code = command.Code.Trim().ToUpperInvariant() }, null,
            cancellationToken);
    }

    /// <summary>Digits in a suggested SKU (owner's choice, Sprint 08b): <c>000124</c>.</summary>
    public const int SkuDigits = 6;

    /// <summary>
    /// The SKU suggested for a new product: one more than the highest all-digit SKU, zero-padded to
    /// <see cref="SkuDigits"/> (longer once past 999999). Only a suggestion; the user may type another.
    /// </summary>
    public async Task<string> NextSkuAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var next = await products.MaxNumericSkuAsync(actor.TenantId, cancellationToken) + 1;
        return next.ToString(new string('0', SkuDigits), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A new in-store EAN-13 (prefix 20) not used by any product of the business, for items without a maker's
    /// barcode. Random rather than sequential so two offline devices are very unlikely to pick the same code.
    /// </summary>
    public async Task<string> GenerateBarcodeAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var number = RandomNumberGenerator.GetInt32(0, 100_000) * 100_000L + RandomNumberGenerator.GetInt32(0, 100_000);
            var code = BarcodeRules.InStoreEan13(GeneratedBarcodePrefix, number);
            if (await products.FindByBarcodeAsync(actor.TenantId, code, cancellationToken) is null)
            {
                return code;
            }
        }

        throw new ValidationException("Couldn't find a free barcode. Try again.");
    }

    internal async Task EnsureBarcodeFreeAsync(Guid tenantId, string code, Guid productId, CancellationToken ct)
    {
        var owner = await products.FindByBarcodeAsync(tenantId, code, ct);
        if (owner is not null && owner.Id != productId)
        {
            throw new ValidationException($"Barcode {code} already belongs to {owner.Sku} {owner.Name}.");
        }
    }

    /// <summary>A service lets go of a product only without stock (docs/SPRINT-39.md); otherwise the stock would be on no screen.</summary>
    private async Task EnsureNoStockAsync(Actor actor, Product product, BusinessArea removed, CancellationToken ct)
    {
        if ((await WithStockAsync(actor, product, removed, ct)).FirstOrDefault() is { } left)
        {
            throw new ValidationException($"{BusinessAreas.Title(left.Area)} still has {left.OnHand.Value:0.###} of {product.Name}. Transfer it to another service or adjust it to zero first.");
        }
    }

    /// <summary>A product whose place follows its type or serial numbers keeps the service that has its stock.</summary>
    private async Task StayWhereStockIsAsync(Actor actor, Product product, BusinessArea before, CancellationToken ct)
    {
        var keep = (await WithStockAsync(actor, product, before & ~product.Areas, ct)).Aggregate(BusinessArea.None, (all, b) => all | b.Area);
        if (keep != BusinessArea.None)
        {
            Rule(() => product.SetAreas(product.Areas | keep, clock.UtcNow));
        }
    }

    private async Task<IReadOnlyList<Domain.Inventory.StockBalance>> WithStockAsync(Actor actor, Product product, BusinessArea services, CancellationToken ct) =>
        services == BusinessArea.None ? []
            : (await stock.ListBalancesAsync(actor.BranchId, [product.Id], ct)).Where(b => (b.Area & services) != 0 && b.OnHand != Quantity.Zero).ToList();

    private async Task<Actor> EnsurePricesAsync(Actor actor, Guid? approvalId, CancellationToken ct)
    {
        var priced = await authorization.EnsureAsync(Permissions.PricesManage, approvalId, ct);
        return actor with { ApprovedBy = actor.ApprovedBy ?? priced.ApprovedBy };
    }

    private async Task<Product> LoadAsync(Actor actor, Guid productId, CancellationToken ct)
    {
        var product = await products.GetAsync(productId, ct);
        return product is not null && product.TenantId == actor.TenantId ? product : throw new ValidationException("Product not found.");
    }

    private async Task CheckReferencesAsync(Guid tenantId, Guid taxCategoryId, Guid? categoryId, Guid? brandId, CancellationToken ct)
    {
        if (!(await taxes.ListCategoriesAsync(tenantId, ct)).Any(t => t.Id == taxCategoryId))
        {
            throw new ValidationException("Choose a tax category.");
        }

        if (categoryId is { } c && c != Guid.Empty && !(await categories.ListAsync(tenantId, ct)).Any(x => x.Id == c && x.IsActive))
        {
            throw new ValidationException("Choose an active category.");
        }

        if (brandId is { } b && b != Guid.Empty && !(await brands.ListAsync(tenantId, ct)).Any(x => x.Id == b && x.IsActive))
        {
            throw new ValidationException("Choose an active brand.");
        }
    }

    private Task SaveAsync(Actor actor, Product product, string action, object values, object? old, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(ct => WriteAsync(actor, product, action, values, old, ct), cancellationToken);

    private async Task WriteAsync(Actor actor, Product product, string action, object values, object? old, CancellationToken ct)
    {
        await outbox.EnqueueAsync(CatalogEvents.ProductUpdated, "product", product.Id, CatalogPayloads.Product(product), ct);
        await auditLog.AppendAsync(Audit(actor, action, "product", product.Id, values, old), ct);
    }

    private static object Snapshot(Product p) => new
    {
        p.Name,
        p.ReceiptName,
        Type = p.Type.ToString(),
        p.TaxCategoryId,
        p.CategoryId,
        p.BrandId,
        p.AllowPriceOverride,
    };
}
