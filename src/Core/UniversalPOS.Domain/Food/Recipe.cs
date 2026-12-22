using System.Text.Json;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Food;

/// <summary>One ingredient of a recipe: what goes into one serving.</summary>
/// <param name="UnitId">The unit it was entered in (18 G of a coffee kept in KG).</param>
/// <param name="QuantityInBase">The same amount in the ingredient's base unit: what leaves the stock.</param>
public sealed record RecipeLine(Guid ProductId, Guid UnitId, decimal Quantity, decimal QuantityInBase);

/// <summary>
/// The recipe of one serving of a menu item (docs/SPRINT-12.md §5), or of one of its sizes. A size without its own recipe uses
/// the one of the item's base unit, and so does a size whose recipe was emptied. Paying a sale takes the ingredients out of
/// the stock.
/// </summary>
public sealed class Recipe : Entity, ITenantOwned
{
    public const int MaxLines = 30;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Recipe(Guid id, Guid tenantId, Guid productId, Guid unitId, IReadOnlyList<RecipeLine> lines, Guid userId, DateTimeOffset now)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        UnitId = Guard.NotEmpty(unitId, nameof(unitId));
        SetLines(lines, userId, now);
    }

    private Recipe() { }

    public Guid TenantId { get; private set; }

    /// <summary>The menu item.</summary>
    public Guid ProductId { get; private set; }

    /// <summary>The item's base unit, or the size this recipe is for.</summary>
    public Guid UnitId { get; private set; }

    public string LinesJson { get; private set; } = null!;

    public Guid UpdatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; }

    public IReadOnlyList<RecipeLine> Lines => JsonSerializer.Deserialize<List<RecipeLine>>(LinesJson, Json) ?? [];

    public void SetLines(IReadOnlyList<RecipeLine> lines, Guid userId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count > MaxLines)
        {
            throw new DomainException($"A recipe has at most {MaxLines} ingredients.");
        }

        if (lines.Any(l => l.ProductId == Guid.Empty || l.UnitId == Guid.Empty))
        {
            throw new DomainException("Choose the ingredient and its unit.");
        }

        if (lines.Any(l => l.ProductId == ProductId))
        {
            throw new DomainException("An item can't be its own ingredient.");
        }

        if (lines.Select(l => l.ProductId).Distinct().Count() != lines.Count)
        {
            throw new DomainException("An ingredient is listed twice.");
        }

        if (lines.Any(l => l.Quantity <= 0 || l.QuantityInBase <= 0 || l.QuantityInBase != decimal.Round(l.QuantityInBase, 4)))
        {
            throw new DomainException("Each ingredient needs an amount more than zero (at most 4 decimals of its stock unit).");
        }

        LinesJson = JsonSerializer.Serialize(lines, Json);
        UpdatedBy = Guard.NotEmpty(userId, nameof(userId));
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }
}
