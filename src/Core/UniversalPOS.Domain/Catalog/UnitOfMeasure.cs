using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

/// <summary>A unit products are counted or sold in (PC, BOX, KG...). Business-wide master data.</summary>
public sealed class UnitOfMeasure : AuditableEntity, ITenantOwned
{
    public const int MaxDecimalPlaces = 3;

    public UnitOfMeasure(Guid id, Guid tenantId, string code, string name, int decimalPlaces, DateTimeOffset createdAt,
        Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Unit code");
        Name = Guard.Required(name, "Unit name", 50);
        DecimalPlaces = ValidDecimals(decimalPlaces);
        IsActive = true;
    }

    private UnitOfMeasure() { }

    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    /// <summary>What people read: the code, or "SACK 25 KG" for one size of a pack (<see cref="PackSizes"/>).</summary>
    public string Label => Words.Label;

    public UnitWords Words => new(Id, Code, Name, IsActive);

    /// <summary>0 = whole pieces only; 3 = e.g. 1.250 kg.</summary>
    public int DecimalPlaces { get; private set; }

    public bool IsActive { get; private set; }

    public void Update(string name, int decimalPlaces, DateTimeOffset now)
    {
        Name = Guard.Required(name, "Unit name", 50);
        DecimalPlaces = ValidDecimals(decimalPlaces);
        Touch(now);
    }

    public void SetActive(bool active, DateTimeOffset now)
    {
        IsActive = active;
        Touch(now);
    }

    /// <summary>True when <paramref name="quantity"/> has no more decimals than this unit allows.</summary>
    /// <summary>Sync download: takes the server's copy (the code never changes; units are matched by id).</summary>
    public void ApplyRemote(string name, int decimalPlaces, bool isActive, long rowVersion, DateTimeOffset updatedAt)
    {
        Name = Guard.Required(name, "Unit name", 50);
        DecimalPlaces = ValidDecimals(decimalPlaces);
        IsActive = isActive;
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    public bool Allows(Quantity quantity) => decimal.Round(quantity.Value, DecimalPlaces) == quantity.Value;

    private static int ValidDecimals(int value) =>
        value is < 0 or > MaxDecimalPlaces
            ? throw new DomainException($"Decimal places must be between 0 and {MaxDecimalPlaces}.")
            : value;
}

/// <summary>Units seeded for every business. Codes never change once released.</summary>
public static class DefaultUnits
{
    public static IReadOnlyList<(string Code, string Name, int DecimalPlaces)> All { get; } =
    [
        ("PC", "Piece", 0),
        ("PACK", "Pack", 0),
        ("BOX", "Box", 0),
        ("CASE", "Case", 0),
        ("KG", "Kilogram", 3),
        ("G", "Gram", 0),
        ("L", "Litre", 3),
        ("ML", "Millilitre", 0),
        ("SACK", "Sack", 0),
        ("TRAY", "Tray", 0),
        ("DOZEN", "Dozen", 0),
        ("BUNDLE", "Bundle", 0),
        ("BOTTLE", "Bottle", 0),
        ("CAN", "Can", 0),
    ];
}
