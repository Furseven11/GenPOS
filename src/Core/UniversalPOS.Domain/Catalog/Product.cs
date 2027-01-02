using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Domain.Catalog;

public enum ProductType
{
    /// <summary>Counted in stock (Sprint 04 keeps a ledger for it).</summary>
    Stock = 1,

    /// <summary>Sold but not counted (e.g. ice, plastic bags).</summary>
    NonStock = 2,

    /// <summary>A service (e.g. delivery, repair labour).</summary>
    Service = 3,

    /// <summary>A dish or drink on a carinderia/restaurant menu (Sprint 08e): not counted in stock; ticked available or sold out.</summary>
    Menu = 4,
}

/// <summary>
/// A product of the business. Master data: versioned, never hard-deleted (deactivate instead). Owns its pack sizes
/// (<see cref="ProductUnit"/>) and barcodes (<see cref="ProductBarcode"/>). Barcode uniqueness across the business is
/// checked by the Application layer and enforced by a unique index.
/// </summary>
public sealed class Product : AuditableEntity, ITenantOwned
{
    public const int NameMaxLength = 120;
    public const int ReceiptNameMaxLength = 32;
    public const int MaxBarcodes = 20;
    public const int SpecsMaxLength = 1000;

    private readonly List<ProductUnit> _units = [];
    private readonly List<ProductBarcode> _barcodes = [];

    public Product(Guid id, Guid tenantId, string sku, string name, string? receiptName, ProductType type, Guid baseUnitId,
        Guid taxCategoryId, Guid? categoryId, Guid? brandId, bool allowPriceOverride, DateTimeOffset createdAt, Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Sku = CatalogText.Sku(sku);
        BaseUnitId = Guard.NotEmpty(baseUnitId, "Base unit");
        _units.Add(new ProductUnit(baseUnitId, Quantity.One));
        IsActive = true;
        Areas = DefaultAreas(type, SerialTracking.None);
        SetDetails(name, receiptName, type, taxCategoryId, categoryId, brandId, allowPriceOverride);

        // Food in a carinderia or restaurant gets the SC/PWD 20 % by default (RA 9994, RA 10754); the owner can switch it off.
        ScPwdQualified = type == ProductType.Menu;
    }

    private Product() { }

    public Guid TenantId { get; private set; }

    public string Sku { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    /// <summary>Short name printed on receipts (fits a 58 mm line). Defaults to the start of <see cref="Name"/>.</summary>
    public string ReceiptName { get; private set; } = null!;

    public ProductType Type { get; private set; }

    public Guid BaseUnitId { get; private set; }

    public Guid TaxCategoryId { get; private set; }

    public Guid? CategoryId { get; private set; }

    public Guid? BrandId { get; private set; }

    /// <summary>The cashier may change the price at the till (with a manager's approval when they lack prices.manage).</summary>
    public bool AllowPriceOverride { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>File name of the product photo in the app's data folder (a small JPEG), or null.</summary>
    public string? ImageFile { get; private set; }

    /// <summary>Qualifies for the SC/PWD 20 % discount and VAT exemption (e.g. medicines). Sprint 06.</summary>
    public bool ScPwdQualified { get; private set; }

    /// <summary>A basic necessity or prime commodity (rice, sugar, cooking oil …) for the SC/PWD 5 % special discount.</summary>
    public bool Bnpc { get; private set; }

    /// <summary>May be returned for a refund (default true).</summary>
    public bool Returnable { get; private set; } = true;

    public void SetComplianceFlags(bool scPwdQualified, bool bnpc, bool returnable, DateTimeOffset now)
    {
        ScPwdQualified = scPwdQualified;
        Bnpc = bnpc;
        Returnable = returnable;
        Touch(now);
    }

    /// <summary>The businesses of the store that list this product (Sprint 15); never empty.</summary>
    public BusinessArea Areas { get; private set; }

    /// <summary>Where a product belongs until someone says otherwise.</summary>
    public static BusinessArea DefaultAreas(ProductType type, SerialTracking serials) =>
        type == ProductType.Menu ? BusinessArea.Carinderia | BusinessArea.FastFood
        : serials != SerialTracking.None ? BusinessArea.Gadgets
        : BusinessArea.Store;

    public void SetAreas(BusinessArea areas, DateTimeOffset now)
    {
        CheckAreas(areas);
        Areas = areas;
        Touch(now);
    }

    private static void CheckAreas(BusinessArea areas)
    {
        if (areas == BusinessArea.None || (areas & ~BusinessArea.All) != 0)
        {
            throw new DomainException("Choose at least one business for this product.");
        }
    }

    /// <summary>The branches that sell it (docs/SPRINT-44.md), as ",ID,ID," so a list can be filtered by it; null = all of them, also those added later.</summary>
    public string? SoldAtKey { get; private set; }

    /// <summary>Empty = every branch.</summary>
    public IReadOnlyList<Guid> SoldAt => SoldAtKey is null ? [] : SoldAtKey.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();

    public bool IsSoldAt(Guid branchId) => SoldAtKey is null || SoldAtKey.Contains(BranchKey(branchId), StringComparison.Ordinal);

    /// <param name="branches">Empty: every branch, also those added later.</param>
    public void SetSoldAt(IReadOnlyCollection<Guid> branches, DateTimeOffset now)
    {
        SoldAtKey = KeyOf(branches);
        Touch(now);
    }

    /// <summary>Sync download: the server's choice, for a product that is otherwise up to date here. The version stays, so nothing is uploaded.</summary>
    public void TakeSoldAt(IReadOnlyCollection<Guid> branches) => SoldAtKey = KeyOf(branches);

    /// <summary>A branch as it stands in <see cref="SoldAtKey"/>: upper case, as SQLite keeps ids.</summary>
    public static string BranchKey(Guid branchId) => branchId.ToString("D").ToUpperInvariant();

    private static string? KeyOf(IReadOnlyCollection<Guid> branches)
    {
        ArgumentNullException.ThrowIfNull(branches);
        if (branches.Contains(Guid.Empty))
        {
            throw new DomainException("Choose the branches that sell this product.");
        }

        return branches.Count == 0 ? null : $",{string.Join(',', branches.Distinct().Order().Select(BranchKey))},";
    }

    /// <summary>Whether each unit is known by its own serial or IMEI (Sprint 14).</summary>
    public SerialTracking SerialTracking { get; private set; }

    /// <summary>The long description ("16GB, 512GB SSD, RTX 4060 …"), apart from the short name (Sprint 14).</summary>
    public string? Specs { get; private set; }

    /// <summary>Own warranty terms; null when the category's apply (Sprint 14).</summary>
    public int? WarrantyReplaceDays { get; private set; }

    public int? WarrantyMonths { get; private set; }

    public WarrantyBy? WarrantyBy { get; private set; }

    public WarrantyTerms? Warranty => WarrantyTerms.From(WarrantyReplaceDays, WarrantyMonths, WarrantyBy);

    /// <summary>Serial numbers, specs and warranty (Sprint 14).</summary>
    public void SetGadgetDetails(SerialTracking serials, string? specs, WarrantyTerms? warranty, DateTimeOffset now)
    {
        SetGadget(serials, specs, warranty);
        Touch(now);
    }

    private void SetGadget(SerialTracking serials, string? specs, WarrantyTerms? warranty)
    {
        if (!Enum.IsDefined(serials))
        {
            throw new DomainException("Unknown kind of serial number.");
        }

        if (serials != SerialTracking.None && Type != ProductType.Stock)
        {
            throw new DomainException("Only stock items have serial numbers.");
        }

        Specs = Guard.Optional(specs, "Specs", SpecsMaxLength);
        FollowDefault(Type, serials);
        SerialTracking = serials;
        WarrantyReplaceDays = warranty?.ReplaceDays;
        WarrantyMonths = warranty?.Months;
        WarrantyBy = warranty?.By;
    }

    /// <summary>Lower-case, accent-free name + receipt name + SKU, for "contains" search.</summary>
    public string SearchKey { get; private set; } = null!;

    public IReadOnlyCollection<ProductUnit> Units => _units;

    public IReadOnlyCollection<ProductBarcode> Barcodes => _barcodes;

    public void Update(string name, string? receiptName, ProductType type, Guid taxCategoryId, Guid? categoryId, Guid? brandId,
        bool allowPriceOverride, DateTimeOffset now)
    {
        SetDetails(name, receiptName, type, taxCategoryId, categoryId, brandId, allowPriceOverride);
        Touch(now);
    }

    /// <summary>Sets or clears the photo file name (a plain file name, no folders).</summary>
    public void SetImage(string? fileName, DateTimeOffset now)
    {
        ShowPicture(fileName);
        Touch(now);
    }

    /// <summary>
    /// The same for a picture from the owner's portal (docs/SPRINT-42.md). The product keeps its version: which picture a device shows is
    /// not part of the shared record, so nothing is uploaded.
    /// </summary>
    public void ShowPicture(string? fileName)
    {
        var name = Guard.Optional(fileName, "Photo file", 100);
        if (name is not null && (name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal)))
        {
            throw new DomainException("The photo file name is not valid.");
        }

        ImageFile = name;
    }

    public void SetActive(bool active, DateTimeOffset now)
    {
        IsActive = active;
        Touch(now);
    }

    /// <summary>How many base units one <paramref name="unitId"/> holds (1 for the base unit).</summary>
    public Quantity QuantityInBase(Guid unitId) =>
        _units.FirstOrDefault(u => u.UnitId == unitId)?.QuantityInBase
        ?? throw new DomainException("This unit is not set up for the product.");

    /// <summary>
    /// The sizes of a menu item (Sprint 12): its other units that hold one serving (SMALL, LARGE). An item with sizes is sold
    /// only by size. A tray of ten orders is a pack, not a size.
    /// </summary>
    public IEnumerable<Guid> SizeUnitIds => Type == ProductType.Menu
        ? _units.Where(u => u.UnitId != BaseUnitId && u.QuantityInBase.Value == 1m).Select(u => u.UnitId)
        : [];

    /// <summary>A unit as it reads on this product (<see cref="PackSizes.Label"/>).</summary>
    public string UnitLabel(Guid unitId, IReadOnlyDictionary<Guid, UnitOfMeasure> all) =>
        PackSizes.Label(unitId, BaseUnitId, _units.Select(u => (u.UnitId, u.QuantityInBase.Value)), id => all.GetValueOrDefault(id)?.Words);

    public bool HasUnit(Guid unitId) => _units.Any(u => u.UnitId == unitId);

    /// <summary>Adds a pack size, e.g. 1 BOX = 24 PC. <paramref name="quantityInBase"/> must be more than zero.</summary>
    public void AddPackSize(Guid unitId, Quantity quantityInBase, DateTimeOffset now)
    {
        Guard.NotEmpty(unitId, "Unit");
        if (HasUnit(unitId))
        {
            throw new DomainException("The product already has this unit.");
        }

        if (quantityInBase <= Quantity.Zero)
        {
            throw new DomainException("A pack must hold more than zero base units.");
        }

        _units.Add(new ProductUnit(unitId, quantityInBase));
        Touch(now);
    }

    public void RemovePackSize(Guid unitId, DateTimeOffset now)
    {
        if (unitId == BaseUnitId)
        {
            throw new DomainException("The base unit can't be removed.");
        }

        var unit = _units.FirstOrDefault(u => u.UnitId == unitId) ?? throw new DomainException("The product has no such unit.");
        if (_barcodes.Any(b => b.UnitId == unitId))
        {
            throw new DomainException("Remove the barcodes of this pack size first.");
        }

        _units.Remove(unit);
        Touch(now);
    }

    /// <summary>Adds a barcode for one of the product's units. Returns the normalised code.</summary>
    public string AddBarcode(string code, Guid unitId, DateTimeOffset now)
    {
        var normalized = BarcodeRules.Normalize(code);
        if (!HasUnit(unitId))
        {
            throw new DomainException("Add the pack size before giving it a barcode.");
        }

        if (_barcodes.Any(b => b.Code == normalized))
        {
            throw new DomainException($"The product already has barcode {normalized}.");
        }

        if (_barcodes.Count >= MaxBarcodes)
        {
            throw new DomainException($"A product can have at most {MaxBarcodes} barcodes.");
        }

        _barcodes.Add(new ProductBarcode(normalized, unitId));
        Touch(now);
        return normalized;
    }

    public void RemoveBarcode(string code, DateTimeOffset now)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        var barcode = _barcodes.FirstOrDefault(b => b.Code == normalized) ?? throw new DomainException("The product has no such barcode.");
        _barcodes.Remove(barcode);
        Touch(now);
    }

    /// <summary>
    /// Sync download (server wins): takes the server's copy of the product, its pack sizes and barcodes. The photo stays as
    /// it is on this device (pictures come on their own way, docs/SPRINT-42.md). The base unit can't change: the stock ledger counts in it.
    /// </summary>
    public void ApplyRemote(RemoteProduct remote, long rowVersion, DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(remote);
        if (remote.BaseUnitId != BaseUnitId)
        {
            throw new DomainException("The product's base unit can't change.");
        }

        var units = remote.Units.Where(u => u.UnitId != BaseUnitId).ToList();
        if (units.Any(u => u.QuantityInBase <= Quantity.Zero) || units.Select(u => u.UnitId).Distinct().Count() != units.Count)
        {
            throw new DomainException("The product's pack sizes are not valid.");
        }

        var codes = remote.Barcodes.Select(b => (Code: BarcodeRules.Normalize(b.Code), b.UnitId)).ToList();
        if (codes.Count > MaxBarcodes || codes.Select(c => c.Code).Distinct().Count() != codes.Count
            || codes.Any(c => c.UnitId != BaseUnitId && units.All(u => u.UnitId != c.UnitId)))
        {
            throw new DomainException("The product's barcodes are not valid.");
        }

        // Validate everything before changing anything.
        var sku = CatalogText.Sku(remote.Sku);
        Guard.Required(remote.Name, "Product name", NameMaxLength);
        Guard.Optional(remote.ReceiptName, "Receipt name", ReceiptNameMaxLength);
        Guard.NotEmpty(remote.TaxCategoryId, "Tax category");
        if (!Enum.IsDefined(remote.Type))
        {
            throw new DomainException("Unknown product type.");
        }

        if (remote.Areas is { } remoteAreas)
        {
            CheckAreas(remoteAreas);
        }

        var soldAt = remote.SoldAt is { } branches ? KeyOf(branches) : SoldAtKey;
        Sku = sku;
        SetDetails(remote.Name, remote.ReceiptName, remote.Type, remote.TaxCategoryId, remote.CategoryId, remote.BrandId, remote.AllowPriceOverride);
        ScPwdQualified = remote.ScPwdQualified;
        Bnpc = remote.Bnpc;
        Returnable = remote.Returnable;
        if (remote.Gadget is { } gadget)
        {
            SetGadget(gadget.Serials, gadget.Specs, gadget.Warranty);
        }

        Areas = remote.Areas ?? Areas;
        SoldAtKey = soldAt;
        IsActive = remote.IsActive;
        _units.RemoveAll(u => u.UnitId != BaseUnitId);
        _units.AddRange(units.Select(u => new ProductUnit(u.UnitId, u.QuantityInBase)));
        _barcodes.Clear();
        _barcodes.AddRange(codes.Select(c => new ProductBarcode(c.Code, c.UnitId)));
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    /// <summary>A product still in its default place moves to the default place of its new type; a chosen place stays.</summary>
    private void FollowDefault(ProductType type, SerialTracking serials)
    {
        if (Areas == DefaultAreas(Type, SerialTracking))
        {
            Areas = DefaultAreas(type, serials);
        }
    }

    private void SetDetails(string name, string? receiptName, ProductType type, Guid taxCategoryId, Guid? categoryId, Guid? brandId,
        bool allowPriceOverride)
    {
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("Unknown product type.");
        }

        Name = Guard.Required(name, "Product name", NameMaxLength);
        var receipt = Guard.Optional(receiptName, "Receipt name", ReceiptNameMaxLength);
        ReceiptName = receipt ?? (Name.Length <= ReceiptNameMaxLength ? Name : Name[..ReceiptNameMaxLength].TrimEnd());
        FollowDefault(type, type == ProductType.Stock ? SerialTracking : SerialTracking.None);
        Type = type;
        if (type != ProductType.Stock)
        {
            SerialTracking = SerialTracking.None;
        }

        TaxCategoryId = Guard.NotEmpty(taxCategoryId, "Tax category");
        CategoryId = categoryId == Guid.Empty ? null : categoryId;
        BrandId = brandId == Guid.Empty ? null : brandId;
        AllowPriceOverride = allowPriceOverride;
        SearchKey = CatalogText.SearchKey(Name, ReceiptName, Sku);
    }
}

/// <summary>A unit the product is sold or counted in, with how many base units it holds (owned by <see cref="Product"/>).</summary>
public sealed class ProductUnit
{
    internal ProductUnit(Guid unitId, Quantity quantityInBase)
    {
        UnitId = unitId;
        QuantityInBase = quantityInBase;
    }

    private ProductUnit() { }

    public Guid UnitId { get; private set; }

    public Quantity QuantityInBase { get; private set; }
}

/// <summary>A barcode of a product, tied to one of its units (owned by <see cref="Product"/>).</summary>
public sealed class ProductBarcode
{
    internal ProductBarcode(string code, Guid unitId)
    {
        Code = code;
        UnitId = unitId;
    }

    private ProductBarcode() { }

    public string Code { get; private set; } = null!;

    public Guid UnitId { get; private set; }
}

/// <summary>The server's copy of a product, as the sync download hands it to <see cref="Product.ApplyRemote"/>.</summary>
/// <param name="Areas">Null in a copy written by an app from before Sprint 15, which changes nothing.</param>
/// <param name="SoldAt">The branches that sell it; empty = all of them, null changes nothing.</param>
public sealed record RemoteProduct(
    string Sku,
    string Name,
    string? ReceiptName,
    ProductType Type,
    Guid BaseUnitId,
    Guid TaxCategoryId,
    Guid? CategoryId,
    Guid? BrandId,
    bool AllowPriceOverride,
    bool ScPwdQualified,
    bool Bnpc,
    bool Returnable,
    bool IsActive,
    IReadOnlyList<(Guid UnitId, Quantity QuantityInBase)> Units,
    IReadOnlyList<(string Code, Guid UnitId)> Barcodes,
    RemoteGadget? Gadget = null,
    BusinessArea? Areas = null,
    IReadOnlyList<Guid>? SoldAt = null);

/// <summary>Serials, specs and warranty from the server; a copy written by an app from before Sprint 14 has none and changes nothing.</summary>
public sealed record RemoteGadget(SerialTracking Serials, string? Specs, WarrantyTerms? Warranty);
