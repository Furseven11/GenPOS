using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Food;

public enum PickKind
{
    Size = 0,
    Meal = 1,
    MealPart = 2,
    AddOns = 3,
}

/// <summary>One button of the choices panel.</summary>
/// <param name="Price">The full price for a size; what it adds for anything else.</param>
public sealed record PickOption(string Name, decimal? Price, bool Unavailable, Guid? ProductId = null, Guid? UnitId = null, Guid? MealId = null,
    bool Large = false, decimal Amount = 0);

/// <summary>One row of the choices panel with what is picked in it.</summary>
public sealed class PickSection(PickKind kind, Guid id, string name, int min, int max, IReadOnlyList<PickOption> options)
{
    private readonly List<PickOption> _picked = [];

    public PickKind Kind { get; } = kind;

    /// <summary>The meal part or the add-on group; empty for the size and meal rows.</summary>
    public Guid Id { get; } = id;

    public string Name { get; } = name;

    public int Min { get; } = min;

    public int Max { get; } = max;

    public IReadOnlyList<PickOption> Options { get; } = options;

    public IReadOnlyList<PickOption> Picked => _picked;

    public bool IsPicked(PickOption option) => _picked.Contains(option);

    public bool IsComplete => _picked.Count >= Min;

    internal void Set(PickOption option)
    {
        if (Max == 1)
        {
            _picked.Clear();
        }

        _picked.Add(option);
    }

    internal void Remove(PickOption option) => _picked.Remove(option);
}

/// <summary>
/// The choices panel of a fast order (docs/SPRINT-12.md §3): size, meal, its parts, changes and extras, all on one panel and in
/// any order. Only a choice that must be made is asked for: a meal starts with the first available side and drink. The price
/// shown is a guide while choosing; <see cref="CartPricer"/> prices the lines this builds.
/// </summary>
public sealed class ItemPicker
{
    private readonly ItemChoicesView _view;

    public ItemPicker(ItemChoicesView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _view = view;
        if (view.Sizes.Count > 0)
        {
            Size = new PickSection(PickKind.Size, Guid.Empty, "Size", 1, 1,
                view.Sizes.Select(s => new PickOption(s.Name, s.Price, s.Price is null, UnitId: s.UnitId, Amount: s.Price ?? 0)).ToList());
            if (Size.Options.Count(o => !o.Unavailable) == 1)
            {
                Size.Set(Size.Options.First(o => !o.Unavailable));
            }
        }

        if (view.Meals.Count > 0)
        {
            var options = new List<PickOption> { new("Item only", null, false) };
            foreach (var m in view.Meals)
            {
                options.Add(new PickOption(m.Name, m.Price, false, MealId: m.Id));
                if (m.LargePrice is { } large)
                {
                    options.Add(new PickOption($"{m.Name} (Large)", large, false, MealId: m.Id, Large: true));
                }
            }

            Meal = new PickSection(PickKind.Meal, Guid.Empty, "Make it a meal", 1, 1, options);
            Meal.Set(options[0]);
        }

        Groups = view.Groups.Select(g => new PickSection(PickKind.AddOns, g.Id, g.Name, g.MinChoices, g.MaxChoices,
            g.Choices.Select(c => new PickOption(c.Name, c.ProductId is null ? null : c.Price, c.Unavailable, c.ProductId, c.UnitId, Amount: c.Price)).ToList()))
            .ToList();
    }

    public string Name => _view.Name;

    public PickSection? Size { get; }

    public PickSection? Meal { get; }

    /// <summary>The side, drink and so on of the picked meal; empty for the item only.</summary>
    public IReadOnlyList<PickSection> Parts { get; private set; } = [];

    public IReadOnlyList<PickSection> Groups { get; }

    public IEnumerable<PickSection> Sections =>
        (Size is null ? [] : new[] { Size }).Concat(Meal is null ? [] : [Meal]).Concat(Parts).Concat(Groups);

    public decimal Quantity { get; private set; } = 1;

    public string? Note { get; set; }

    public void SetQuantity(decimal quantity) => Quantity = Math.Clamp(quantity, 1, 999);

    /// <summary>Picks or unpicks an option. A row that needs a choice keeps one: tapping another replaces it.</summary>
    public void Toggle(PickSection section, PickOption option)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(option);
        if (option.Unavailable)
        {
            throw new ValidationException($"{option.Name} is sold out.");
        }

        if (section.IsPicked(option))
        {
            if (section is { Min: 1, Max: 1 })
            {
                return;
            }

            section.Remove(option);
            return;
        }

        if (section.Max > 1 && section.Picked.Count >= section.Max)
        {
            throw new ValidationException($"{section.Name}: pick at most {section.Max}.");
        }

        section.Set(option);
        if (section.Kind == PickKind.Meal)
        {
            BuildParts(option);
        }
    }

    /// <summary>The meal's rows. Upsizing keeps the side and drink already picked.</summary>
    private void BuildParts(PickOption meal)
    {
        var before = Parts.SelectMany(p => p.Picked).Select(o => o.ProductId).ToHashSet();
        if (meal.MealId is not { } id)
        {
            Parts = [];
            return;
        }

        Parts = _view.Meals.First(m => m.Id == id).Parts.Select(p =>
        {
            decimal PriceOf(MealChoiceView c) => meal.Large ? c.LargePrice : c.Price;
            var first = p.Choices.FirstOrDefault(c => !c.Unavailable);
            var options = p.Choices.Select(c => new PickOption(meal.Large ? c.LargeName : c.Name, first is null ? 0 : PriceOf(c) - PriceOf(first), c.Unavailable,
                c.ProductId, meal.Large ? c.LargeUnitId : c.UnitId, Amount: PriceOf(c))).ToList();
            var section = new PickSection(PickKind.MealPart, p.Id, p.Name, 1, 1, options);
            if ((options.FirstOrDefault(o => !o.Unavailable && before.Contains(o.ProductId)) ?? options.FirstOrDefault(o => !o.Unavailable)) is { } pick)
            {
                section.Set(pick);
            }

            return section;
        }).ToList();
    }

    public decimal UnitTotal => (Size is null ? _view.BasePrice ?? 0 : Size.Picked.Sum(o => o.Amount)) + Parts.Concat(Groups).SelectMany(s => s.Picked).Sum(o => o.Amount);

    public decimal Total => UnitTotal * Quantity;

    /// <summary>What still has to be picked, in the words of the panel; null when the item can be added.</summary>
    public string? Missing => Sections.FirstOrDefault(s => !s.IsComplete) is not { } s ? null
        : s.Kind == PickKind.Size ? $"Pick the size of the {_view.Name}."
        : s.Min == 1 ? $"{s.Name}: pick one." : $"{s.Name}: pick at least {s.Min}.";

    /// <summary>The changes without a product ("No onion") and the typed note, as one note on the line.</summary>
    public string? FullNote
    {
        get
        {
            var notes = Groups.SelectMany(g => g.Picked).Where(o => o.ProductId is null).Select(o => o.Name).ToList();
            if (!string.IsNullOrWhiteSpace(Note))
            {
                notes.Add(Note.Trim());
            }

            return notes.Count == 0 ? null : string.Join(", ", notes);
        }
    }

    /// <summary>The item's line and one line per part and extra, pointing at it.</summary>
    /// <param name="index">Where the item's line goes in the cart.</param>
    public IReadOnlyList<CartLineInput> Build(int index)
    {
        if (Missing is { } missing)
        {
            throw new ValidationException(missing);
        }

        var note = FullNote;
        if (note is { Length: > SaleLine.NoteMaxLength })
        {
            throw new ValidationException($"The changes and the note together are at most {SaleLine.NoteMaxLength} letters.");
        }

        var meal = Meal?.Picked[0];
        var lines = new List<CartLineInput>
        {
            new(_view.ProductId, Size?.Picked[0].UnitId ?? _view.BaseUnitId, Quantity, Note: note, MealId: meal?.MealId, MealLarge: meal?.Large == true),
        };
        lines.AddRange(Parts.Concat(Groups).SelectMany(s => s.Picked.Where(o => o.ProductId is not null)
            .Select(o => new CartLineInput(o.ProductId!.Value, o.UnitId!.Value, Quantity, AddOnOf: index, AddOnGroupId: s.Id))));
        return lines;
    }

    /// <summary>Shows a line that is already in the order: its size, meal, parts, extras, changes and note.</summary>
    public void Load(IReadOnlyList<CartLineInput> lines, int index)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var line = lines[index];
        Quantity = line.Quantity;
        if (Size is not null && Size.Options.FirstOrDefault(o => o.UnitId == line.UnitId) is { } size)
        {
            Size.Set(size);
        }

        if (Meal is not null && Meal.Options.FirstOrDefault(o => o.MealId == line.MealId && o.Large == (line.MealId is not null && line.MealLarge)) is { } meal)
        {
            Meal.Set(meal);
            BuildParts(meal);
        }

        var children = lines.Where(l => l.AddOnOf == index).ToList();
        foreach (var section in Parts.Concat(Groups))
        {
            foreach (var child in children.Where(c => c.AddOnGroupId == section.Id))
            {
                if (section.Options.FirstOrDefault(o => o.ProductId == child.ProductId && !section.IsPicked(o)) is { } option)
                {
                    section.Set(option);
                }
            }
        }

        // "No onion, less ice, para kay Ana": the words that are changes go back to their buttons, the rest is the typed note.
        var typed = new List<string>();
        foreach (var word in (line.Note ?? string.Empty).Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            var found = Groups.Select(g => (Group: g, Option: g.Options.FirstOrDefault(o => o.ProductId is null && o.Name == word && !g.IsPicked(o))))
                .FirstOrDefault(x => x.Option is not null && x.Group.Picked.Count < x.Group.Max);
            if (found.Option is null)
            {
                typed.Add(word);
            }
            else
            {
                found.Group.Set(found.Option);
            }
        }

        Note = typed.Count == 0 ? null : string.Join(", ", typed);
    }

    /// <summary>
    /// Puts the picked item in the cart: at the end, or in place of the line being changed. The other lines keep their add-ons,
    /// and the changed line keeps its discount and SC/PWD ticks where they still fit. Returns the line's index.
    /// </summary>
    public int Apply(List<CartLineInput> cart, int? replace = null)
    {
        ArgumentNullException.ThrowIfNull(cart);
        if (replace is not { } index)
        {
            var at = cart.Count;
            cart.AddRange(Build(at));
            return at;
        }

        var old = cart[index];
        var result = new List<CartLineInput>();
        var map = new Dictionary<int, int>();
        var newIndex = 0;
        for (var i = 0; i < cart.Count; i++)
        {
            if (i == index)
            {
                newIndex = result.Count;
                map[i] = newIndex;
                var built = Build(newIndex);
                var picks = old.Picks is { } p && p.Sum(x => x.Quantity) <= Quantity ? p : null;
                result.Add(built[0] with
                {
                    Discount = old.Discount,
                    DiscountPercent = old.DiscountPercent,
                    OverridePrice = built[0].UnitId == old.UnitId ? old.OverridePrice : null,
                    Picks = picks,
                });
                result.AddRange(built.Skip(1).Select(l => l with { Picks = picks })); // who ate the burger also ate its fries
            }
            else if (cart[i].AddOnOf != index)
            {
                map[i] = result.Count;
                // The new add-ons already point at the new place; only lines of the old cart are mapped, and a dish always comes first.
                result.Add(cart[i].AddOnOf is { } parent ? cart[i] with { AddOnOf = map[parent] } : cart[i]);
            }
        }

        cart.Clear();
        cart.AddRange(result);
        return newIndex;
    }
}
