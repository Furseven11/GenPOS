using System.Globalization;
using System.Text.RegularExpressions;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

/// <summary>A unit as both the counters and the portal know it.</summary>
public sealed record UnitWords(Guid Id, string Code, string Name, bool IsActive = true)
{
    /// <summary>What people read: "SACK", or "SACK 25 KG" for a unit that is one size of a pack.</summary>
    public string Label => PackSizes.Read(Code, Name) is null ? Code : Name;
}

/// <summary>The unit a new pack uses.</summary>
/// <param name="IsNew">It has to be made first.</param>
public sealed record PackUnit(Guid Id, string Code, string Name, bool IsNew);

/// <summary>
/// One product can come in several sizes of the same pack: a sack of 25 KG and a sack of 50 KG (docs/SPRINT-53.md). Prices, barcodes, stock and sales all go
/// by the unit, so a second size is a unit of its own, made by itself: code SACK-25-KG, name "SACK 25 KG". Older apps sell it like any other unit.
/// </summary>
public static partial class PackSizes
{
    private const int MaxLength = 20; // of a unit code

    /// <summary>Another size of the unit the product is counted in, such as half a kilo: "PACK 0.5 KG".</summary>
    private const string OfBase = "PACK";

    /// <param name="Pack">SACK.</param>
    public sealed record Size(string Pack, decimal Holds, string BaseCode);

    /// <summary>The size a unit stands for; null for an ordinary unit.</summary>
    public static Size? Read(string code, string name)
    {
        var m = Pattern().Match(name);
        return m.Success && CodeOf(name) == code && decimal.TryParse(m.Groups["holds"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var holds)
            ? new Size(m.Groups["pack"].Value, holds, m.Groups["unit"].Value) : null;
    }

    /// <summary>The label already says how much it holds.</summary>
    public static bool SaysSize(string label) => Pattern().IsMatch(label);

    /// <summary>"SACK of 50 KG", and "SACK 25 KG" as it is.</summary>
    public static string WithSize(string label, decimal holds, string baseLabel) =>
        SaysSize(label) ? label : string.Create(CultureInfo.InvariantCulture, $"{label} of {holds:0.####} {baseLabel}");

    /// <summary>A unit as it reads on this product: a plain SACK says its size too when the product has another size of it.</summary>
    public static string Label(Guid unitId, Guid baseUnitId, IEnumerable<(Guid UnitId, decimal Holds)> packs, Func<Guid, UnitWords?> find)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(find);
        if (find(unitId) is not { } unit)
        {
            return "?";
        }

        if (unitId == baseUnitId || unit.Label != unit.Code || find(baseUnitId) is not { } counted)
        {
            return unit.Label;
        }

        decimal? own = null;
        var others = false;
        foreach (var p in packs)
        {
            if (p.UnitId == unitId)
            {
                own = p.Holds;
            }
            else if (find(p.UnitId) is { } other && Read(other.Code, other.Name)?.Pack == unit.Code)
            {
                others = true;
            }
        }

        return others && own is { } holds && NameOf(unit.Code, holds, counted.Code) is { Length: <= MaxLength } full ? full : unit.Code;
    }

    /// <summary>The unit for a pack that is added: the chosen one, or a size of it when the product has that one already.</summary>
    /// <param name="packs">What the product has now.</param>
    /// <param name="sized">Say the size even for the first one, because more are added with it.</param>
    public static PackUnit For(UnitWords chosen, UnitWords baseUnit, decimal holds, IReadOnlyCollection<(Guid UnitId, decimal Holds)> packs, IReadOnlyCollection<UnitWords> all,
        Func<string, Guid> newId, bool sized = false)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(baseUnit);
        ArgumentNullException.ThrowIfNull(newId);
        if (holds <= 0)
        {
            throw new DomainException("A pack must hold more than zero base units.");
        }

        if (chosen.Id != baseUnit.Id && Read(chosen.Code, chosen.Name) is { } fixedSize)
        {
            CheckHolds(chosen, holds, fixedSize);
            return packs.Any(p => p.UnitId == chosen.Id) ? throw new DomainException($"The product already has {chosen.Label}.") : new PackUnit(chosen.Id, chosen.Code, chosen.Name, false);
        }

        var isBase = chosen.Id == baseUnit.Id;
        if (isBase && holds == 1)
        {
            throw new DomainException($"{baseUnit.Code} is the unit the product is counted in already. Type another size, or choose another unit.");
        }

        var pack = isBase ? OfBase : chosen.Code;
        var name = NameOf(pack, holds, baseUnit.Code);
        var units = all.ToDictionary(u => u.Id);
        var same = packs.Where(p => p.UnitId != baseUnit.Id && units.TryGetValue(p.UnitId, out var u)
            && (u.Code == pack || (Read(u.Code, u.Name) is { } s && s.Pack == pack && s.BaseCode == baseUnit.Code))).ToList();
        if (same.Any(p => p.Holds == holds))
        {
            throw new DomainException($"The product already has {name}.");
        }

        if (!isBase && !sized && same.Count == 0)
        {
            return new PackUnit(chosen.Id, chosen.Code, chosen.Name, false);
        }

        if (name.Length > MaxLength)
        {
            throw new DomainException($"\"{name}\" is too long for a unit. Choose another unit for this size.");
        }

        var code = CodeOf(name);
        if (all.FirstOrDefault(u => string.Equals(u.Code, code, StringComparison.OrdinalIgnoreCase)) is not { } known)
        {
            return new PackUnit(newId(code), code, name, true);
        }

        return known.Label != name ? throw new DomainException($"There is already another unit with the code {code}. Choose another unit for this size.")
            : !known.IsActive ? throw new DomainException($"The unit {name} is switched off. Switch it on in Units first.")
            : new PackUnit(known.Id, known.Code, known.Name, false);
    }

    /// <summary>A unit that says 25 KG can't be made to hold 30.</summary>
    public static void CheckHolds(UnitWords unit, decimal holds)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (Read(unit.Code, unit.Name) is { } size)
        {
            CheckHolds(unit, holds, size);
        }
    }

    private static void CheckHolds(UnitWords unit, decimal holds, Size size)
    {
        if (size.Holds != holds)
        {
            throw new DomainException(string.Create(CultureInfo.InvariantCulture,
                $"{unit.Label} holds {size.Holds:0.####}, not {holds:0.####}. For another size, add a new pack and remove this one."));
        }
    }

    /// <summary>A file may name a size that this business doesn't have yet: SACK-25-KG holding 25 of KG.</summary>
    public static string? NameFrom(string code, decimal holds, string baseCode)
    {
        ArgumentNullException.ThrowIfNull(code);
        var end = CodeOf(NameOf(string.Empty, holds, baseCode)); // "-25-KG"
        return code.Length > end.Length && code.EndsWith(end, StringComparison.OrdinalIgnoreCase) && NameOf(code[..^end.Length].ToUpperInvariant(), holds, baseCode) is var name
            && Read(code.ToUpperInvariant(), name) is not null ? name : null;
    }

    private static string NameOf(string pack, decimal holds, string baseCode) =>
        string.Create(CultureInfo.InvariantCulture, $"{pack} {holds:0.####} {baseCode}");

    private static string CodeOf(string name) => name.Replace(' ', '-').Replace('.', '-');

    [GeneratedRegex(@"^(?<pack>[A-Z0-9][A-Z0-9-]*) (?<holds>[0-9]+(?:\.[0-9]{1,4})?) (?<unit>[A-Z0-9][A-Z0-9-]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
