using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.App.ViewModels;

/// <summary>One choice of a meal part ("Fries, Regular, ₱35; in the large meal Large, ₱50").</summary>
public sealed partial class MealChoiceEditor(MealItemView item) : ObservableObject
{
    public const string SameAsNormal = "Same as normal meal";

    public Guid ProductId => item.ProductId;

    public string Name => item.Name;

    public IReadOnlyList<string> SizeNames { get; } = item.Units.Select(u => u.Name).ToList();

    public IReadOnlyList<string> LargeSizeNames { get; } = [SameAsNormal, .. item.Units.Select(u => u.Name)];

    /// <summary>An item without sizes has nothing to pick here.</summary>
    public bool HasSizes => item.Units.Count > 1;

    [ObservableProperty]
    public partial string? Size { get; set; } = item.Units.Count == 0 ? null : item.Units[0].Name;

    [ObservableProperty]
    public partial string PriceText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLarge))]
    public partial string? LargeSize { get; set; } = SameAsNormal;

    public bool HasLarge => LargeSize is not null && LargeSize != SameAsNormal;

    [ObservableProperty]
    public partial string LargePriceText { get; set; } = string.Empty;

    public Guid UnitOf(string? name) => item.Units.FirstOrDefault(u => u.Name == name)?.UnitId ?? Guid.Empty;

    public string NameOf(Guid unit) => item.Units.FirstOrDefault(u => u.UnitId == unit)?.Name ?? SizeNames.FirstOrDefault() ?? string.Empty;
}

/// <summary>A part of the meal: Side, Drink.</summary>
public sealed partial class MealPartEditor : ObservableObject
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    public ObservableCollection<MealChoiceEditor> Choices { get; } = [];
}

/// <summary>A meal while it is edited.</summary>
public sealed partial class MealEditor : ObservableObject
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public ObservableCollection<SelectableItem> Categories { get; } = [];

    /// <summary>Single items the meal is offered with, besides the categories.</summary>
    public ObservableCollection<FoodProductRef> Items { get; } = [];

    public ObservableCollection<MealPartEditor> Parts { get; } = [];
}

/// <summary>"Make it a meal" (docs/SPRINT-12.md §3): what it is offered with, and the side and drink with their prices inside the meal.</summary>
public sealed partial class MealsViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private const int MaxListed = 25;
    private FastFoodSettings _settings = FastFoodSettings.Default;
    private IReadOnlyList<TillCategory> _categories = [];
    private bool _loaded;

    public ObservableCollection<MealEditor> Meals { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent), nameof(NoMeals))]
    public partial MealEditor? Current { get; set; }

    public bool HasCurrent => Current is not null;

    public bool NoMeals => Meals.Count == 0;

    public async Task LoadAsync()
    {
        if (_loaded)
        {
            return;
        }

        var loaded = await RunAsync(async (sp, _) =>
        {
            var handler = sp.GetRequiredService<FastFoodHandler>();
            var settings = await handler.GetSettingsAsync();
            var categories = await sp.GetRequiredService<TillService>().ListCategoriesAsync(TillProducts.MenuOnly);
            var refs = (await sp.GetRequiredService<FoodHandler>().ProductsAsync(settings.MealList.SelectMany(m => m.ProductIds).Distinct().ToList())).ToDictionary(p => p.Id);
            var parts = new Dictionary<Guid, MealItemView>();
            foreach (var id in settings.MealList.SelectMany(m => m.Parts).SelectMany(p => p.Choices).Select(c => c.ProductId).Distinct())
            {
                parts[id] = await handler.MealItemAsync(id);
            }

            return (settings, categories, refs, parts);
        });
        if (loaded.settings is null)
        {
            return;
        }

        _loaded = true;
        (_settings, _categories, var refs, var parts) = loaded;
        Meals.Clear();
        foreach (var m in _settings.MealList)
        {
            var editor = NewEditor(m.Id, m.Name, m.CategoryIds);
            foreach (var id in m.ProductIds.Where(refs.ContainsKey))
            {
                editor.Items.Add(refs[id]);
            }

            foreach (var p in m.Parts)
            {
                var part = new MealPartEditor { Id = p.Id, Name = p.Name };
                foreach (var c in p.Choices)
                {
                    var choice = new MealChoiceEditor(parts[c.ProductId]) { PriceText = Price(c.Price) };
                    choice.Size = choice.NameOf(c.UnitId);
                    if (c.LargeUnitId is { } large)
                    {
                        choice.LargeSize = choice.NameOf(large);
                        choice.LargePriceText = Price(c.LargePrice ?? c.Price);
                    }

                    part.Choices.Add(choice);
                }

                editor.Parts.Add(part);
            }

            Meals.Add(editor);
        }

        Select(Meals.FirstOrDefault());
    }

    private static string Price(decimal p) => p.ToString("0.##", CultureInfo.CurrentCulture);

    private MealEditor NewEditor(Guid id, string name, IReadOnlyCollection<Guid> categoryIds)
    {
        var editor = new MealEditor { Id = id, Name = name };
        foreach (var c in _categories)
        {
            editor.Categories.Add(new SelectableItem(c.Id, c.Id.ToString(), c.Name, null, categoryIds.Contains(c.Id)));
        }

        return editor;
    }

    [RelayCommand]
    private void Select(MealEditor? meal)
    {
        Current = meal;
        OnPropertyChanged(nameof(NoMeals));
        foreach (var m in Meals)
        {
            m.IsSelected = m == meal;
        }
    }

    /// <summary>A new meal starts with a side and a drink, the usual two parts.</summary>
    [RelayCommand]
    private void AddMeal()
    {
        var editor = NewEditor(Guid.CreateVersion7(), Meals.Count == 0 ? "Meal" : string.Empty, []);
        editor.Parts.Add(new MealPartEditor { Name = "Side" });
        editor.Parts.Add(new MealPartEditor { Name = "Drink" });
        Meals.Add(editor);
        Select(editor);
    }

    [RelayCommand]
    private async Task RemoveMealAsync()
    {
        if (Current is { } meal && await navigator.ConfirmAsync("Remove meal", $"Stop offering {(meal.Name.Length == 0 ? "this meal" : meal.Name)}? Save to keep the change. Past sales keep its name."))
        {
            Meals.Remove(meal);
            Select(Meals.FirstOrDefault());
        }
    }

    [RelayCommand]
    private void AddPart() => Current?.Parts.Add(new MealPartEditor());

    [RelayCommand]
    private void RemovePart(MealPartEditor? part)
    {
        if (part is not null)
        {
            Current?.Parts.Remove(part);
        }
    }

    [RelayCommand]
    private void RemoveChoice(MealChoiceEditor? choice)
    {
        foreach (var p in Current?.Parts.ToList() ?? [])
        {
            if (choice is not null && p.Choices.Remove(choice))
            {
                return;
            }
        }
    }

    [RelayCommand]
    private void RemoveItem(FoodProductRef? item)
    {
        if (item is not null)
        {
            Current?.Items.Remove(item);
        }
    }

    [RelayCommand]
    private async Task AddItemAsync()
    {
        if (Current is { } meal && await FindProductAsync("Offered with") is { } item && meal.Items.All(i => i.Id != item.Id))
        {
            meal.Items.Add(item);
        }
    }

    [RelayCommand]
    private async Task AddChoiceAsync(MealPartEditor? part)
    {
        if (part is null || await FindProductAsync(part.Name.Length == 0 ? "Add a choice" : $"Add a {part.Name.ToLowerInvariant()}") is not { } item)
        {
            return;
        }

        if (part.Choices.Any(c => c.ProductId == item.Id))
        {
            ErrorMessage = $"{item.Name} is already in this part.";
            return;
        }

        var view = await RunAsync((sp, _) => sp.GetRequiredService<FastFoodHandler>().MealItemAsync(item.Id));
        if (view is not null)
        {
            part.Choices.Add(new MealChoiceEditor(view) { PriceText = view.Units.Count > 0 && view.Units[0].Price is { } p ? Price(p) : string.Empty });
        }
    }

    /// <summary>Asks for part of the name, then lets the user tap the item.</summary>
    private async Task<FoodProductRef?> FindProductAsync(string title)
    {
        var text = await navigator.PromptAsync(title, "Type part of the item's name, or leave it empty to see the menu", "Find", 60);
        if (text is null)
        {
            return null;
        }

        var found = await RunAsync((sp, _) => sp.GetRequiredService<FastFoodHandler>().FindItemsAsync(text));
        if (found is null)
        {
            return null;
        }

        if (found.Count == 0)
        {
            ErrorMessage = $"No item found for \"{text.Trim()}\". Add it in Products first.";
            return null;
        }

        var listed = found.Take(MaxListed).ToList();
        var labels = listed.Select(p => $"{p.Name} ({p.Sku})").ToList();
        var pick = await navigator.ChooseAsync(found.Count > MaxListed ? $"{title} (first {MaxListed}; type more letters to narrow it)" : title, labels);
        return pick is null ? null : listed[labels.IndexOf(pick)];
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        ErrorMessage = null;
        var meals = new List<MealOffer>();
        foreach (var m in Meals)
        {
            var parts = new List<MealPart>();
            foreach (var p in m.Parts)
            {
                var choices = new List<MealChoice>();
                foreach (var c in p.Choices)
                {
                    if (!Numbers.TryParse(c.PriceText, out var price) || (c.HasLarge && !Numbers.TryParse(c.LargePriceText, out _)))
                    {
                        ErrorMessage = $"{m.Name}, {p.Name}: enter the price of {c.Name} inside the meal (0 is allowed).";
                        Select(m);
                        return;
                    }

                    Numbers.TryParse(c.LargePriceText, out var large);
                    choices.Add(new MealChoice(c.ProductId, c.UnitOf(c.Size), price, c.HasLarge ? c.UnitOf(c.LargeSize) : null, c.HasLarge ? large : null));
                }

                parts.Add(new MealPart(p.Id, p.Name, choices));
            }

            meals.Add(new MealOffer(m.Id, m.Name, m.Items.Select(i => i.Id).ToList(), m.Categories.Where(c => c.IsSelected).Select(c => c.Id).ToList(), parts));
        }

        // The board may have been arranged since this screen opened: change the meals only.
        if (await RunAsync(async (sp, approvalId) =>
            {
                var handler = sp.GetRequiredService<FastFoodHandler>();
                await handler.SaveSettingsAsync(new SaveFastFoodCommand(await handler.GetSettingsAsync() with { Meals = meals }, approvalId));
            }))
        {
            Notify.Show(NoticeKind.Success, "The order screen offers them from the next item on.", "Meals saved");
        }
    }
}
