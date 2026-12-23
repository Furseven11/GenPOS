using System.Text.Json.Serialization;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Gadgets;

/// <summary>
/// An item with an agreed price on a quotation, package, reservation or repair (docs/SPRINT-14.md §3). A snapshot: the names
/// and price stay as they were. Kept as JSON with its document.
/// </summary>
/// <param name="Price">Price of one <paramref name="UnitId"/>, VAT included.</param>
/// <param name="Slot">PC builds: the part's place, e.g. "Processor".</param>
/// <param name="Serials">Units set aside or used, as <see cref="UnitSerial.Text"/>.</param>
/// <param name="TracksStock">A stock item (labour and fees are not).</param>
public sealed record AgreedLine(
    Guid ProductId,
    Guid UnitId,
    string Sku,
    string Name,
    string UnitCode,
    decimal Quantity,
    decimal QuantityInBase,
    decimal Price,
    string? Slot = null,
    IReadOnlyList<string>? Serials = null,
    bool TracksStock = true)
{
    public const int MaxLines = 100;
    public const int SlotMaxLength = 40;

    [JsonIgnore]
    public decimal Amount => decimal.Round(Price * Quantity, 2, MidpointRounding.AwayFromZero);

    public static decimal Total(IEnumerable<AgreedLine> lines) => lines.Sum(l => l.Amount);

    /// <summary>Checks the lines of a document and returns them as a plain list.</summary>
    internal static IReadOnlyList<AgreedLine> Check(IEnumerable<AgreedLine>? lines, bool required)
    {
        var list = (lines ?? []).ToList();
        if (list.Count == 0 && required)
        {
            throw new DomainException("Add at least one item.");
        }

        if (list.Count > MaxLines)
        {
            throw new DomainException($"At most {MaxLines} items.");
        }

        return list.Select(l =>
        {
            Guard.NotEmpty(l.ProductId, "Product");
            Guard.NotEmpty(l.UnitId, "Unit");
            var name = Guard.Required(l.Name, "Name", 200);
            if (l.Quantity <= 0 || l.QuantityInBase <= 0)
            {
                throw new DomainException($"{name}: the quantity must be more than zero.");
            }

            if (l.Price < 0 || l.Price != decimal.Round(l.Price, 2) || l.Price > Money.MaxAbsolute)
            {
                throw new DomainException($"{name}: enter the price in pesos and centavos.");
            }

            return l with
            {
                Sku = Guard.Required(l.Sku, "SKU", 60),
                Name = name,
                UnitCode = Guard.Required(l.UnitCode, "Unit", 20),
                Slot = Guard.Optional(l.Slot, "Slot", SlotMaxLength),
                Serials = l.Serials is { Count: > 0 } s ? s.ToList() : null,
            };
        }).ToList();
    }
}
