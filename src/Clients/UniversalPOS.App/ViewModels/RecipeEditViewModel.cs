using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>One ingredient of the recipe.</summary>
public sealed partial class IngredientEditor : ObservableObject
{
    private readonly IngredientView _view;

    public IngredientEditor(IngredientView view, bool isNew)
    {
        _view = view;
        UnitCodes = view.Units.Select(u => u.Code).ToList();
        Unit = view.Units.FirstOrDefault(u => u.UnitId == view.UnitId)?.Code ?? UnitCodes.FirstOrDefault();
        QuantityText = isNew ? string.Empty : Numbers.Quantity(view.Quantity);
    }

    public Guid ProductId => _view.ProductId;

    public string Name => _view.Name;

    public IReadOnlyList<string> UnitCodes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CostText))]
    public partial string QuantityText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CostText))]
    public partial string? Unit { get; set; }

    private IngredientUnit? Chosen => _view.Units.FirstOrDefault(u => u.Code == Unit);

    public Guid UnitId => Chosen?.UnitId ?? Guid.Empty;

    public decimal? Quantity => Numbers.TryParse(QuantityText, out var q) && q > 0 ? q : null;

    /// <summary>What this ingredient adds to one serving; null when costs are hidden from this user.</summary>
    public decimal? Cost => _view.Cost is { } c && Quantity is { } q && Chosen is { } u ? q * u.InBase * c : null;

    public string CostText => Cost is { } c ? Numbers.Money(c) : string.Empty;
}

/// <summary>The recipe of one menu item, or of one of its sizes.</summary>
public sealed partial class RecipeEditViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private Guid _productId;
    private Guid _unitId;

    public ObservableCollection<IngredientEditor> Ingredients { get; } = [];

    /// <summary>Tapping a category lists its ingredients, so nothing has to be typed.</summary>
    public CategoryFilter Filter => field ??= new(FindAsync);

    public ObservableCollection<IngredientView> Found { get; } = [];

    [ObservableProperty]
    public partial string Heading { get; set; } = "Recipe";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string? NoteText { get; set; }

    public bool HasNote => NoteText is not null;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CostText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool NoIngredients { get; set; } = true;

    /// <summary>The food services that sell the item: ingredients come from their items.</summary>
    private BusinessArea? _services;

    public void Open(Guid productId, Guid unitId)
    {
        _productId = productId;
        _unitId = unitId;
    }

    public async Task LoadAsync()
    {
        if (Ingredients.Count > 0 || _productId == Guid.Empty)
        {
            return;
        }

        var (product, unit) = (_productId, _unitId);
        var view = await RunAsync((sp, _) => sp.GetRequiredService<RecipeHandler>().GetAsync(product, unit));
        if (view is null)
        {
            return;
        }

        _services = view.Areas == BusinessArea.None ? null : view.Areas;
        await Filter.LoadAsync(Runner, _services, stockOnly: true);
        Heading = view.Title;
        NoteText = view.FallbackNote;
        foreach (var i in view.Ingredients)
        {
            Add(new IngredientEditor(i, isNew: false));
        }

        Summarise();
    }

    private void Add(IngredientEditor editor)
    {
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IngredientEditor.CostText))
            {
                Summarise();
            }
        };
        Ingredients.Add(editor);
    }

    private void Summarise()
    {
        NoIngredients = Ingredients.Count == 0;
        var costs = Ingredients.Where(i => i.Cost is not null).Sum(i => i.Cost ?? 0);
        CostText = costs > 0 ? $"One serving costs about {Numbers.Money(decimal.Round(costs, 2))}" : string.Empty;
    }

    [RelayCommand]
    private async Task FindAsync()
    {
        var (text, category, services) = (SearchText, Filter.SelectedId, _services);
        var found = await RunAsync(async (sp, _) =>
            await sp.GetRequiredService<RecipeHandler>().FindIngredientsAsync(text,
                categoryIds: category is { } id ? await sp.GetRequiredService<ItemCategories>().WithSubcategoriesAsync(id) : null, area: services));
        Found.Clear();
        foreach (var f in found ?? [])
        {
            Found.Add(f);
        }

        if (found is { Count: 0 } && !string.IsNullOrWhiteSpace(text))
        {
            ErrorMessage = $"No stock product found for \"{text.Trim()}\". Ingredients are stock items of this service: add them in its Products, or use an item from another service.";
        }
    }

    [RelayCommand]
    private void AddIngredient(IngredientView? view)
    {
        if (view is null)
        {
            return;
        }

        if (Ingredients.Any(i => i.ProductId == view.ProductId))
        {
            Notify.Show(NoticeKind.Info, $"{view.Name} is already in this recipe.");
            return;
        }

        Add(new IngredientEditor(view, isNew: true));
        Found.Clear();
        SearchText = string.Empty;
        Summarise();
    }

    [RelayCommand]
    private void RemoveIngredient(IngredientEditor? row)
    {
        if (row is not null)
        {
            Ingredients.Remove(row);
            Summarise();
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Ingredients.FirstOrDefault(i => i.Quantity is null) is { } missing)
        {
            ErrorMessage = $"{missing.Name}: enter how much goes into one serving.";
            return;
        }

        var command = new SaveRecipeCommand(_productId, _unitId, Ingredients.Select(i => new RecipeLineInput(i.ProductId, i.UnitId, i.Quantity ?? 0)).ToList());
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<RecipeHandler>().SaveAsync(command with { ApprovalId = approvalId })))
        {
            Notify.Show(NoticeKind.Success, Ingredients.Count == 0 ? "Nothing is taken from stock for it." : "Every sale from now on takes these from stock.", $"{Heading}: recipe saved");
            await navigator.BackAsync();
        }
    }
}
