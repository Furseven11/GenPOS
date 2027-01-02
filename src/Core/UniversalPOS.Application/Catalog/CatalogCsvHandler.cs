using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Catalog;

public sealed record CatalogImportIssue(int Line, string? Sku, string Message);

/// <summary>What an import would do (preview) or did (import). Nothing is written while <see cref="Errors"/> has entries.</summary>
public sealed record CatalogImportSummary(
    int Rows,
    int NewProducts,
    int UpdatedProducts,
    int UnchangedProducts,
    int NewCategories,
    int NewBrands,
    int NewBarcodes,
    int PriceChanges,
    IReadOnlyList<CatalogImportIssue> Errors)
{
    public bool CanImport => Errors.Count == 0 && Rows > 0;
}

/// <summary>
/// Catalog export and import as CSV, one row per product unit (format in docs/CATALOG-CSV.md). Import never deletes:
/// it creates products, updates their details, adds pack sizes and barcodes, sets default prices, and creates missing
/// categories and brands. The whole file is checked first; if any row is wrong nothing is written.
/// </summary>
public sealed class CatalogCsvHandler(
    IAuthorizationService authorization,
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories,
    IBrandRepository brands,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IStockRepository stock,
    Licensing.LicenceGate licences,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const int MaxRows = 50_000;
    public const int MaxErrors = 200;

    public static readonly IReadOnlyList<string> Columns =
        ["sku", "name", "receipt_name", "type", "category", "brand", "unit", "qty_in_base", "barcodes", "price", "tax", "active", "sc_pwd", "bnpc",
            "returnable", "used_in"];

    /// <summary>The whole catalog with today's default prices. Needs catalog.manage (it lists every price).</summary>
    public async Task<string> ExportAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, null, cancellationToken);
        return await BuildCsvAsync(actor.TenantId, products, units, categories, brands, taxes, priceLists, prices, clock.UtcNow, cancellationToken);
    }

    /// <summary>The catalog of <paramref name="tenantId"/> as CSV, read through the given repositories (also used on a backup file's database).</summary>
    public static async Task<string> BuildCsvAsync(Guid tenantId, IProductRepository products, IUnitRepository units, ICategoryRepository categories,
        IBrandRepository brands, ITaxRepository taxes, IPriceListRepository priceLists, IPriceRepository prices, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(units);
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(brands);
        ArgumentNullException.ThrowIfNull(taxes);
        ArgumentNullException.ThrowIfNull(priceLists);
        ArgumentNullException.ThrowIfNull(prices);
        var all = await products.ListAllAsync(tenantId, cancellationToken);
        var unitById = (await units.ListAsync(tenantId, cancellationToken)).ToDictionary(u => u.Id);
        var paths = CatalogSetupHandler.ToItems(await categories.ListAsync(tenantId, cancellationToken))
            .ToDictionary(c => c.Id, c => c.Path.Replace(" › ", " > ", StringComparison.Ordinal));
        var brandById = (await brands.ListAsync(tenantId, cancellationToken)).ToDictionary(b => b.Id, b => b.Name);
        var taxById = (await taxes.ListCategoriesAsync(tenantId, cancellationToken)).ToDictionary(t => t.Id, t => t.Code);
        var defaultList = (await priceLists.ListAsync(tenantId, cancellationToken)).FirstOrDefault(l => l.IsDefault);
        var priceRows = all.Count == 0 || defaultList is null
            ? []
            : await prices.ListForPriceListAsync(defaultList.Id, cancellationToken);
        var pricesBy = priceRows.ToLookup(p => (p.ProductId, p.UnitId));

        var sb = new StringBuilder("﻿");
        Csv.AppendRecord(sb, Columns);
        foreach (var p in all.OrderBy(p => p.Sku, StringComparer.Ordinal))
        {
            var first = true;
            foreach (var u in p.Units.OrderBy(u => u.UnitId == p.BaseUnitId ? 0 : 1).ThenBy(u => u.QuantityInBase))
            {
                var price = defaultList is null ? null : PriceResolver.InForce(pricesBy[(p.Id, u.UnitId)], defaultList.Id, now)?.Amount;
                Csv.AppendRecord(sb,
                [
                    p.Sku,
                    first ? Csv.ProtectText(p.Name) : "",
                    first ? Csv.ProtectText(p.ReceiptName) : "",
                    first ? TypeText(p.Type) : "",
                    first && p.CategoryId is { } c ? Csv.ProtectText(paths.GetValueOrDefault(c)) : "",
                    first && p.BrandId is { } b ? Csv.ProtectText(brandById.GetValueOrDefault(b)) : "",
                    unitById.TryGetValue(u.UnitId, out var unit) ? unit.Code : "",
                    u.QuantityInBase.Value.ToString("0.####", CultureInfo.InvariantCulture),
                    string.Join('|', p.Barcodes.Where(x => x.UnitId == u.UnitId).Select(x => x.Code).Order(StringComparer.Ordinal)),
                    price?.Amount.ToString("0.00##", CultureInfo.InvariantCulture) ?? "",
                    first ? taxById.GetValueOrDefault(p.TaxCategoryId) ?? "" : "",
                    first ? (p.IsActive ? "yes" : "no") : "",
                    first ? (p.ScPwdQualified ? "yes" : "no") : "",
                    first ? (p.Bnpc ? "yes" : "no") : "",
                    first ? (p.Returnable ? "yes" : "no") : "",
                    first ? AreasText(p.Areas) : "",
                ]);
                first = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>Checks the file and reports what would change. Writes nothing.</summary>
    public async Task<CatalogImportSummary> PreviewAsync(string csv, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, null, cancellationToken);
        await licences.EnsureFeatureAsync(PlanFeatures.Import, cancellationToken);
        var plan = await PlanAsync(actor, csv, cancellationToken);
        return plan.Summary;
    }

    /// <summary>Imports the file in one transaction. Needs prices.manage as well when it changes prices.</summary>
    public async Task<CatalogImportSummary> ImportAsync(string csv, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, approvalId, cancellationToken);
        await licences.EnsureFeatureAsync(PlanFeatures.Import, cancellationToken);
        var plan = await PlanAsync(actor, csv, cancellationToken);
        if (!plan.Summary.CanImport)
        {
            return plan.Summary;
        }

        if (plan.Prices.Count > 0)
        {
            var priced = await authorization.EnsureAsync(Permissions.PricesManage, approvalId, cancellationToken);
            actor = actor with { ApprovedBy = actor.ApprovedBy ?? priced.ApprovedBy };
        }

        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            foreach (var unit in plan.NewUnits)
            {
                units.Add(unit);
                await outbox.EnqueueAsync(CatalogEvents.UnitUpserted, "unit", unit.Id, CatalogPayloads.Unit(unit), ct);
            }

            foreach (var category in plan.NewCategories)
            {
                categories.Add(category);
                await outbox.EnqueueAsync(CatalogEvents.CategoryUpserted, "category", category.Id, CatalogPayloads.Category(category), ct);
            }

            foreach (var brand in plan.NewBrands)
            {
                brands.Add(brand);
                await outbox.EnqueueAsync(CatalogEvents.BrandUpserted, "brand", brand.Id, CatalogPayloads.Brand(brand), ct);
            }

            if (plan.NewDefaultList is { } list)
            {
                priceLists.Add(list);
                await outbox.EnqueueAsync(CatalogEvents.PriceListCreated, "price_list", list.Id,
                    CatalogPayloads.PriceList(list), ct);
            }

            foreach (var change in plan.Products)
            {
                if (change.Existing is null)
                {
                    products.Add(change.Target);
                    await outbox.EnqueueAsync(CatalogEvents.ProductCreated, "product", change.Target.Id, CatalogPayloads.Product(change.Target), ct);
                }
                else if (change.Changed)
                {
                    Apply(change, now);
                    await outbox.EnqueueAsync(CatalogEvents.ProductUpdated, "product", change.Existing.Id, CatalogPayloads.Product(change.Existing), ct);
                }
            }

            foreach (var draft in plan.Prices)
            {
                var price = new ProductPrice(ids.NewId(), actor.TenantId, draft.ListId, draft.ProductId, draft.UnitId, new Money(draft.Amount), now,
                    now, actor.UserId);
                prices.Add(price);
                await outbox.EnqueueAsync(CatalogEvents.PriceSet, "product_price", price.Id, CatalogPayloads.Price(price), ct);
            }

            var s = plan.Summary;
            await auditLog.AppendAsync(CatalogGuard.Audit(actor, "catalog.imported", "catalog", actor.TenantId, new
            {
                s.Rows,
                s.NewProducts,
                s.UpdatedProducts,
                s.NewCategories,
                s.NewBrands,
                s.NewBarcodes,
                s.PriceChanges,
            }), ct);
        }, cancellationToken);
        return plan.Summary;
    }

    private static string AreasText(BusinessArea areas) =>
        string.Join('|', BusinessAreas.Each(areas).Select(a => a.ToString().ToLowerInvariant()));

    private static BusinessArea? ParseAreas(string text)
    {
        var result = BusinessArea.None;
        foreach (var part in text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = BusinessAreas.Each(BusinessArea.All).FirstOrDefault(a => string.Equals(a.ToString(), part, StringComparison.OrdinalIgnoreCase));
            if (match == BusinessArea.None)
            {
                return null;
            }

            result |= match;
        }

        return result == BusinessArea.None ? null : result;
    }

    private static void Apply(ProductChange change, DateTimeOffset now)
    {
        var p = change.Existing!;
        var t = change.Target;
        if (change.DetailsChanged)
        {
            p.Update(t.Name, t.ReceiptName, t.Type, t.TaxCategoryId, t.CategoryId, t.BrandId, p.AllowPriceOverride, now);
        }

        if (p.IsActive != t.IsActive)
        {
            p.SetActive(t.IsActive, now);
        }

        if (p.ScPwdQualified != t.ScPwdQualified || p.Bnpc != t.Bnpc || p.Returnable != t.Returnable)
        {
            p.SetComplianceFlags(t.ScPwdQualified, t.Bnpc, t.Returnable, now);
        }

        if (p.Areas != t.Areas)
        {
            p.SetAreas(t.Areas, now);
        }

        foreach (var u in t.Units.Where(u => !p.HasUnit(u.UnitId)))
        {
            p.AddPackSize(u.UnitId, u.QuantityInBase, now);
        }

        foreach (var b in t.Barcodes.Where(b => p.Barcodes.All(x => x.Code != b.Code)))
        {
            p.AddBarcode(b.Code, b.UnitId, now);
        }
    }

    private sealed record ImportRow(int Line, string Sku, Dictionary<string, string> Values)
    {
        public string Get(string column) => Values.TryGetValue(column, out var v) ? v.Trim() : string.Empty;
    }

    private sealed record ProductChange(Product? Existing, Product Target, bool DetailsChanged, bool Changed, int NewBarcodes);

    private sealed record PriceDraft(Guid ListId, Guid ProductId, Guid UnitId, decimal Amount);

    private sealed record ImportPlan(
        CatalogImportSummary Summary,
        IReadOnlyList<ProductChange> Products,
        IReadOnlyList<UnitOfMeasure> NewUnits,
        IReadOnlyList<Category> NewCategories,
        IReadOnlyList<Brand> NewBrands,
        PriceList? NewDefaultList,
        IReadOnlyList<PriceDraft> Prices);

    private async Task<ImportPlan> PlanAsync(Actor actor, string csv, CancellationToken ct)
    {
        var errors = new List<CatalogImportIssue>();
        var empty = new ImportPlan(new CatalogImportSummary(0, 0, 0, 0, 0, 0, 0, 0, errors), [], [], [], [], null, []);
        if (string.IsNullOrWhiteSpace(csv))
        {
            errors.Add(new CatalogImportIssue(0, null, "The file is empty."));
            return empty;
        }

        var records = Csv.Parse(csv);
        if (records.Count < 2)
        {
            errors.Add(new CatalogImportIssue(1, null, "The file has no product rows."));
            return empty;
        }

        var header = records[0].Fields.Select(h => h.Trim().ToLowerInvariant()).ToList();
        foreach (var required in new[] { "sku", "name", "unit" })
        {
            if (!header.Contains(required))
            {
                errors.Add(new CatalogImportIssue(1, null, $"Column '{required}' is missing."));
            }
        }

        foreach (var unknown in header.Where(h => !Columns.Contains(h) && !Inventory.StockCsvImporter.Columns.Contains(h)))
        {
            errors.Add(new CatalogImportIssue(1, null, $"Unknown column '{unknown}'."));
        }

        if (records.Count - 1 > MaxRows)
        {
            errors.Add(new CatalogImportIssue(0, null, $"The file has more than {MaxRows:N0} rows. Split it into smaller files."));
        }

        if (errors.Count > 0)
        {
            return empty;
        }

        var rows = new List<ImportRow>();
        foreach (var (line, fields) in records.Skip(1))
        {
            if (fields.Count > header.Count)
            {
                errors.Add(new CatalogImportIssue(line, null, "The row has more values than the header."));
                continue;
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < fields.Count; i++)
            {
                values[header[i]] = fields[i];
            }

            var skuText = values.GetValueOrDefault("sku")?.Trim() ?? string.Empty;
            string sku;
            try
            {
                sku = CatalogText.Sku(skuText);
            }
            catch (DomainException ex)
            {
                errors.Add(new CatalogImportIssue(line, skuText, ex.Message));
                continue;
            }

            rows.Add(new ImportRow(line, sku, values));
        }

        var now = clock.UtcNow;
        var unitByCode = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Code, StringComparer.OrdinalIgnoreCase);
        var categoryList = (await categories.ListAsync(actor.TenantId, ct)).ToList();
        var brandList = (await brands.ListAsync(actor.TenantId, ct)).ToList();
        var taxByCode = (await taxes.ListCategoriesAsync(actor.TenantId, ct)).ToDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase);
        var existingProducts = await products.ListAllAsync(actor.TenantId, ct);
        var bySku = existingProducts.ToDictionary(p => p.Sku, StringComparer.Ordinal);
        var barcodeOwner = existingProducts.SelectMany(p => p.Barcodes.Select(b => (b.Code, p.Sku)))
            .ToDictionary(x => x.Code, x => x.Sku, StringComparer.Ordinal);
        var lists = await priceLists.ListAsync(actor.TenantId, ct);
        var defaultList = lists.FirstOrDefault(l => l.IsDefault);
        var newDefaultList = defaultList is null
            ? new PriceList(SeedIds.For(actor.TenantId, "price-list:default"), actor.TenantId, PriceList.DefaultCode, "Default prices", null, now)
            : null;
        var listId = (defaultList ?? newDefaultList)!.Id;
        var currentPrices = defaultList is null || existingProducts.Count == 0
            ? []
            : await prices.ListForPriceListAsync(defaultList.Id, ct);
        var pricesBy = currentPrices.ToLookup(p => (p.ProductId, p.UnitId));

        // A service that still has stock of a product keeps it, whatever used_in says (docs/SPRINT-39.md).
        var stocked = (await stock.ListBalancesAsync(actor.BranchId, null, ct)).Where(b => b.OnHand != Quantity.Zero).ToLookup(b => b.ProductId, b => b.Area);

        var newUnits = new List<UnitOfMeasure>();
        var newCategories = new List<Category>();
        var newBrands = new List<Brand>();
        var changes = new List<ProductChange>();
        var priceDrafts = new List<PriceDraft>();
        var rowCount = rows.Count;

        foreach (var group in rows.GroupBy(r => r.Sku, StringComparer.Ordinal))
        {
            if (errors.Count >= MaxErrors)
            {
                break;
            }

            var groupRows = group.ToList();
            var first = groupRows[0];
            var errorCountBefore = errors.Count;
            void Error(ImportRow row, string message) => errors.Add(new CatalogImportIssue(row.Line, row.Sku, message));

            bySku.TryGetValue(first.Sku, out var existing);

            // Product-level values come from the first row of the SKU; blank keeps the current value on an update.
            var name = Csv.UnprotectText(first.Get("name"));
            var receiptName = Csv.UnprotectText(first.Get("receipt_name"));
            var typeText = first.Get("type");
            var categoryText = Csv.UnprotectText(first.Get("category"));
            var brandText = Csv.UnprotectText(first.Get("brand"));
            var taxText = first.Get("tax");
            var activeText = first.Get("active");
            var flagValues = new Dictionary<string, bool>
            {
                ["sc_pwd"] = existing?.ScPwdQualified ?? false,
                ["bnpc"] = existing?.Bnpc ?? false,
                ["returnable"] = existing?.Returnable ?? true,
            };
            foreach (var flag in flagValues.Keys.ToList())
            {
                var text = first.Get(flag);
                if (text.Length == 0)
                {
                    continue;
                }

                if (TryParseBool(text, out var value))
                {
                    flagValues[flag] = value;
                }
                else
                {
                    Error(first, $"{flag} '{text}' should be yes or no.");
                }
            }

            var areasText = first.Get("used_in");
            BusinessArea? areas = null;
            if (areasText.Length > 0 && (areas = ParseAreas(areasText)) is null)
            {
                Error(first, $"used_in '{areasText}' should be store, carinderia, fastfood or gadgets, with | between them.");
            }

            ProductType type = existing?.Type ?? ProductType.Stock;
            if (typeText.Length > 0 && !TryParseType(typeText, out type))
            {
                Error(first, $"Type '{typeText}' is not stock, nonstock or service.");
            }

            var taxCategoryId = existing?.TaxCategoryId;
            if (taxText.Length > 0)
            {
                if (taxByCode.TryGetValue(taxText, out var tax))
                {
                    taxCategoryId = tax.Id;
                }
                else
                {
                    Error(first, $"Tax '{taxText}' is not one of {string.Join(", ", taxByCode.Keys)}.");
                }
            }
            else if (taxCategoryId is null && taxByCode.TryGetValue("VAT", out var vat))
            {
                taxCategoryId = vat.Id;
            }

            var active = existing?.IsActive ?? true;
            if (activeText.Length > 0 && !TryParseBool(activeText, out active))
            {
                Error(first, $"Active '{activeText}' should be yes or no.");
            }

            var categoryId = existing?.CategoryId;
            if (categoryText.Length > 0)
            {
                try
                {
                    categoryId = ResolveCategory(categoryText, actor, categoryList, newCategories, now);
                }
                catch (DomainException ex)
                {
                    Error(first, ex.Message);
                }
            }

            var brandId = existing?.BrandId;
            if (brandText.Length > 0)
            {
                var brand = brandList.FirstOrDefault(b => string.Equals(b.Name, brandText, StringComparison.CurrentCultureIgnoreCase));
                if (brand is null)
                {
                    try
                    {
                        brand = new Brand(ids.NewId(), actor.TenantId, brandText, now, actor.UserId);
                        brandList.Add(brand);
                        newBrands.Add(brand);
                    }
                    catch (DomainException ex)
                    {
                        Error(first, ex.Message);
                    }
                }

                brandId = brand?.Id;
            }

            if (name.Length == 0)
            {
                name = existing?.Name ?? string.Empty;
            }

            if (receiptName.Length == 0 && existing is not null && existing.ReceiptName != Truncate(existing.Name))
            {
                receiptName = existing.ReceiptName;
            }

            // Units: the first row is the base unit (qty_in_base 1 or blank); later rows are pack sizes.
            var unitRows = new List<(ImportRow Row, UnitOfMeasure Unit, Quantity Qty)>();
            foreach (var row in groupRows)
            {
                var code = row.Get("unit");
                var qtyText = row.Get("qty_in_base");
                var qty = Quantity.One;
                if (qtyText.Length > 0)
                {
                    if (!decimal.TryParse(qtyText, NumberStyles.Number, CultureInfo.InvariantCulture, out var q) || q <= 0)
                    {
                        Error(row, $"qty_in_base '{qtyText}' should be a number above zero.");
                        continue;
                    }

                    qty = new Quantity(q);
                }

                if (!unitByCode.TryGetValue(code, out var unit) && unitRows.Count > 0 && PackSizes.NameFrom(code, qty.Value, unitRows[0].Unit.Code) is { } size)
                {
                    unit = NewUnit(code.ToUpperInvariant(), size);
                }

                if (unit is null)
                {
                    Error(row, code.Length == 0 ? "Unit is missing." : $"Unit '{code}' doesn't exist. Add it under Units first.");
                    continue;
                }

                if (unitRows.Count > 0 && groupRows.Count(r => string.Equals(r.Get("unit"), code, StringComparison.OrdinalIgnoreCase)) > 1
                    && existing?.Units.Any(u => u.UnitId == unit.Id && u.UnitId != existing.BaseUnitId && u.QuantityInBase == qty) != true)
                {
                    // The same pack in several sizes, such as SACK of 25 and SACK of 50 (docs/SPRINT-53.md).
                    try
                    {
                        var pack = PackSizes.For(unit.Words, unitRows[0].Unit.Words, qty.Value, unitRows.Skip(1).Select(u => (u.Unit.Id, u.Qty.Value)).ToList(),
                            unitByCode.Values.Select(u => u.Words).ToList(), c => SeedIds.Unit(actor.TenantId, c), sized: true);
                        unit = pack.IsNew ? NewUnit(pack.Code, pack.Name) : unitByCode[pack.Code];
                    }
                    catch (DomainException ex)
                    {
                        Error(row, ex.Message);
                        continue;
                    }
                }

                if (unitRows.Any(u => u.Unit.Id == unit.Id))
                {
                    Error(row, $"Unit {unit.Code} appears twice for this SKU.");
                    continue;
                }

                unitRows.Add((row, unit, qty));
            }

            if (errors.Count > errorCountBefore || unitRows.Count == 0)
            {
                continue;
            }

            var baseRow = unitRows[0];
            if (baseRow.Qty != Quantity.One)
            {
                Error(baseRow.Row, "The first row of a SKU is its base unit and needs qty_in_base 1.");
                continue;
            }

            if (existing is not null && existing.BaseUnitId != baseRow.Unit.Id)
            {
                Error(baseRow.Row, "The base unit of an existing product can't change. Put its base unit on the first row.");
                continue;
            }

            if (taxCategoryId is null)
            {
                Error(first, "Tax is missing.");
                continue;
            }

            // Build the target state on a scratch product so every domain rule is checked without touching the real one.
            Product target;
            try
            {
                target = new Product(existing?.Id ?? ids.NewId(), actor.TenantId, first.Sku, name,
                    receiptName.Length == 0 ? null : receiptName, type, baseRow.Unit.Id, taxCategoryId.Value, categoryId, brandId,
                    existing?.AllowPriceOverride ?? false, now, actor.UserId);
                if (!active)
                {
                    target.SetActive(false, now);
                }

                target.SetComplianceFlags(flagValues["sc_pwd"], flagValues["bnpc"], flagValues["returnable"], now);

                // Blank keeps the current place; a product still in its default place follows its new type.
                var keep = existing is null || existing.Areas == Product.DefaultAreas(existing.Type, existing.SerialTracking)
                    ? Product.DefaultAreas(type, type == ProductType.Stock ? existing?.SerialTracking ?? default : default)
                    : existing.Areas;
                target.SetAreas(stocked[target.Id].Aggregate(areas ?? keep, (all, service) => all | service), now);

                foreach (var u in existing?.Units.Where(u => u.UnitId != existing.BaseUnitId) ?? [])
                {
                    target.AddPackSize(u.UnitId, u.QuantityInBase, now);
                }

                foreach (var b in existing?.Barcodes ?? [])
                {
                    target.AddBarcode(b.Code, b.UnitId, now);
                }
            }
            catch (DomainException ex)
            {
                Error(first, ex.Message);
                continue;
            }

            var newBarcodes = 0;
            foreach (var (row, unit, qty) in unitRows)
            {
                try
                {
                    if (unit.Id != target.BaseUnitId)
                    {
                        if (!baseRow.Unit.Allows(qty))
                        {
                            Error(row, $"{baseRow.Unit.Code} allows at most {baseRow.Unit.DecimalPlaces} decimal places.");
                            continue;
                        }

                        if (target.HasUnit(unit.Id))
                        {
                            if (target.QuantityInBase(unit.Id) != qty)
                            {
                                Error(row, $"{unit.Code} already holds {target.QuantityInBase(unit.Id).Value:0.####} base units. "
                                           + "Pack sizes can't be changed by import.");
                                continue;
                            }
                        }
                        else
                        {
                            target.AddPackSize(unit.Id, qty, now);
                        }
                    }

                    foreach (var raw in row.Get("barcodes").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var code = BarcodeRules.Normalize(raw);
                        if (barcodeOwner.TryGetValue(code, out var ownerSku) && ownerSku != first.Sku)
                        {
                            Error(row, $"Barcode {code} already belongs to {ownerSku}.");
                            continue;
                        }

                        if (target.Barcodes.Any(b => b.Code == code))
                        {
                            if (target.Barcodes.First(b => b.Code == code).UnitId != unit.Id)
                            {
                                Error(row, $"Barcode {code} is already on another unit of this product.");
                            }

                            continue;
                        }

                        target.AddBarcode(code, unit.Id, now);
                        barcodeOwner[code] = first.Sku;
                        newBarcodes++;
                    }

                    var priceText = row.Get("price");
                    if (priceText.Length > 0)
                    {
                        if (!decimal.TryParse(priceText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount < 0)
                        {
                            Error(row, $"Price '{priceText}' should be a number of zero or more.");
                            continue;
                        }

                        var current = existing is null ? null : PriceResolver.InForce(pricesBy[(existing.Id, unit.Id)], listId, now)?.Amount;
                        var money = new Money(amount);
                        if (current != money)
                        {
                            priceDrafts.Add(new PriceDraft(listId, target.Id, unit.Id, money.Amount));
                        }
                    }
                }
                catch (DomainException ex)
                {
                    Error(row, ex.Message);
                }
            }

            if (errors.Count > errorCountBefore)
            {
                continue;
            }

            var detailsChanged = existing is not null &&
                                 (existing.Name != target.Name || existing.ReceiptName != target.ReceiptName || existing.Type != target.Type
                                  || existing.TaxCategoryId != target.TaxCategoryId || existing.CategoryId != target.CategoryId
                                  || existing.BrandId != target.BrandId);
            var changed = existing is null || detailsChanged || existing.IsActive != target.IsActive
                          || existing.ScPwdQualified != target.ScPwdQualified || existing.Bnpc != target.Bnpc || existing.Returnable != target.Returnable
                          || existing.Areas != target.Areas
                          || existing.Units.Count != target.Units.Count || newBarcodes > 0;
            changes.Add(new ProductChange(existing, target, detailsChanged, changed, newBarcodes));
        }

        var summary = new CatalogImportSummary(
            rowCount,
            changes.Count(c => c.Existing is null),
            changes.Count(c => c.Existing is not null && c.Changed),
            changes.Count(c => c.Existing is not null && !c.Changed),
            newCategories.Count,
            newBrands.Count,
            changes.Sum(c => c.NewBarcodes),
            priceDrafts.Count,
            errors.OrderBy(e => e.Line).Take(MaxErrors).ToList());
        return new ImportPlan(summary, changes, newUnits, newCategories, newBrands, priceDrafts.Count > 0 ? newDefaultList : null, priceDrafts);

        UnitOfMeasure NewUnit(string code, string name)
        {
            var made = new UnitOfMeasure(SeedIds.Unit(actor.TenantId, code), actor.TenantId, code, name, 0, now, actor.UserId);
            newUnits.Add(made);
            unitByCode[code] = made;
            return made;
        }
    }

    private Guid ResolveCategory(string path, Actor actor, List<Category> all, List<Category> created, DateTimeOffset now)
    {
        var parts = path.Split(['>', '›'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            throw new DomainException("Category is empty.");
        }

        if (parts.Length > Category.MaxDepth)
        {
            throw new DomainException($"Categories go at most {Category.MaxDepth} levels deep.");
        }

        Category? parent = null;
        foreach (var part in parts)
        {
            var match = all.FirstOrDefault(c => c.ParentId == parent?.Id && string.Equals(c.Name, part, StringComparison.CurrentCultureIgnoreCase));
            if (match is null)
            {
                match = new Category(ids.NewId(), actor.TenantId, part, parent, now, actor.UserId);
                all.Add(match);
                created.Add(match);
            }

            parent = match;
        }

        return parent!.Id;
    }

    private static string Truncate(string name) =>
        name.Length <= Product.ReceiptNameMaxLength ? name : name[..Product.ReceiptNameMaxLength].TrimEnd();

    private static string TypeText(ProductType type) => type switch
    {
        ProductType.NonStock => "nonstock",
        ProductType.Service => "service",
        ProductType.Menu => "menu",
        _ => "stock",
    };

    private static bool TryParseType(string text, out ProductType type)
    {
        switch (text.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant())
        {
            case "stock":
                type = ProductType.Stock;
                return true;
            case "nonstock":
                type = ProductType.NonStock;
                return true;
            case "service":
                type = ProductType.Service;
                return true;
            case "menu":
            case "menuitem":
                type = ProductType.Menu;
                return true;
            default:
                type = ProductType.Stock;
                return false;
        }
    }

    private static bool TryParseBool(string text, out bool value)
    {
        switch (text.ToLowerInvariant())
        {
            case "yes" or "y" or "true" or "1":
                value = true;
                return true;
            case "no" or "n" or "false" or "0":
                value = false;
                return true;
            default:
                value = true;
                return false;
        }
    }
}
