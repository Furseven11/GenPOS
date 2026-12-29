using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;

namespace UniversalPOS.App.ViewModels;

/// <summary>A menu item or size on the recipes screen.</summary>
public sealed record RecipeListRow(RecipeRow Row)
{
    public string Title => Row.SizeName is null ? Row.Name : $"{Row.Name} · {Row.SizeName}";

    public bool IsMissing => Row.Ingredients == 0;

    public string Detail
    {
        get
        {
            if (Row.Ingredients == 0)
            {
                return Row.SizeName == "All sizes" ? "No recipe for all sizes" : "No recipe: nothing is taken from stock";
            }

            var parts = new List<string> { $"{Row.Ingredients} ingredient{(Row.Ingredients == 1 ? string.Empty : "s")}" };
            if (!Row.HasOwnRecipe)
            {
                parts.Add("same as all sizes");
            }

            if (Row.Cost is { } cost)
            {
                parts.Add($"costs {Numbers.Money(cost)}");
            }

            if (Row.CostPercent is { } percent)
            {
                parts.Add($"{Numbers.Quantity(percent)}% of the price");
            }

            return string.Join(" · ", parts);
        }
    }

    public string PriceText => Row.Price is { } p ? Numbers.Money(p) : string.Empty;
}

/// <summary>Recipes (docs/SPRINT-12.md §5): what goes into one serving, so selling it takes the ingredients from stock.</summary>
public sealed partial class RecipesViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<RecipeListRow> Rows { get; } = [];

    public CategoryFilter Categories => field ??= new(LoadAsync);

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var text = SearchText;
        var rows = await RunAsync((sp, _) => sp.GetRequiredService<RecipeHandler>().ListAsync(text));
        if (rows is null)
        {
            return;
        }

        await Categories.LoadAsync(Runner, null, ProductKind.MenuItems);
        var inCategory = await Categories.ItemsAsync(Runner);
        Rows.Clear();
        foreach (var r in rows.Where(r => inCategory?.Contains(r.ProductId) != false))
        {
            Rows.Add(new RecipeListRow(r));
        }

        IsEmpty = Rows.Count == 0;
    }

    [RelayCommand]
    private Task OpenAsync(RecipeListRow? row) => row is null ? Task.CompletedTask
        : navigator.GoToAsync(Routes.RecipeEdit, new Dictionary<string, object> { [Routes.IdParameter] = row.Row.ProductId, [Routes.UnitParameter] = row.Row.UnitId });
}
