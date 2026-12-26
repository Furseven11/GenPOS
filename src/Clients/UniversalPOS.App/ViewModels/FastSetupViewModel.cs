using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.App.ViewModels;

/// <summary>Setting up fast food and café: every set-up screen in one place, and the few settings that go with them.</summary>
public sealed partial class FastSetupViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private FastFoodSettings _settings = FastFoodSettings.Default;
    private string _letter = "A";

    [ObservableProperty]
    public partial string BoardText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MealsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasRecipes { get; set; }

    [ObservableProperty]
    public partial bool PrintTickets { get; set; }

    [ObservableProperty]
    public partial string LateText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LetterText { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var loaded = await RunAsync(async (sp, _) => (Settings: await sp.GetRequiredService<FastFoodHandler>().GetSettingsAsync(),
            Letter: await sp.GetRequiredService<OpenOrderHandler>().LetterAsync(),
            Modules: await sp.GetRequiredService<UniversalPOS.Application.Licensing.StoreModulesHandler>().ActiveAsync()));
        if (loaded.Settings is not { } s)
        {
            return;
        }

        _settings = s;
        _letter = loaded.Letter;
        HasRecipes = loaded.Modules.Recipes;
        var items = s.BoardList.SelectMany(c => c.ProductIds).Distinct().Count();
        BoardText = s.IsArranged
            ? $"{s.BoardList.Count} categor{(s.BoardList.Count == 1 ? "y" : "ies")} · {items} item{(items == 1 ? string.Empty : "s")}"
            : "Not arranged yet: the menu items show by product category.";
        MealsText = s.MealList.Count == 0 ? "No meals yet." : string.Join(", ", s.MealList.Select(m => m.Name));
        PrintTickets = s.PrintKitchenTickets;
        LateText = s.LateMinutes.ToString(CultureInfo.CurrentCulture);
        LetterText = _letter;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!int.TryParse(LateText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var minutes))
        {
            ErrorMessage = "Late after: enter whole minutes, for example 10.";
            return;
        }

        var letter = LetterText.Trim().ToUpperInvariant();
        var changed = _settings with { PrintKitchenTickets = PrintTickets, LateMinutes = minutes };
        if (!await RunAsync((sp, approvalId) => sp.GetRequiredService<FastFoodHandler>().SaveSettingsAsync(new SaveFastFoodCommand(changed, approvalId))))
        {
            return;
        }

        _settings = changed;
        if (letter != _letter && !await RunAsync((sp, approvalId) => sp.GetRequiredService<OpenOrderHandler>().SetLetterAsync(letter, approvalId)))
        {
            return;
        }

        _letter = letter;
        Notify.Show(NoticeKind.Success, "The next order uses these settings.", "Saved");
    }

    [RelayCommand]
    private Task BoardAsync() => navigator.GoToAsync(Routes.MenuBoard);

    [RelayCommand]
    private Task SelfOrderingAsync() => navigator.GoToAsync(Routes.SelfOrderSetup);

    [RelayCommand]
    private Task SizesAsync() => navigator.GoToAsync(Routes.ItemSizes);

    [RelayCommand]
    private Task MealsAsync() => navigator.GoToAsync(Routes.Meals);

    [RelayCommand]
    private Task ChangesAsync() => navigator.GoToAsync(Routes.FoodSettings);

    [RelayCommand]
    private Task RecipesAsync() => navigator.GoToAsync(Routes.Recipes);

    [RelayCommand]
    private Task SoldOutAsync() => navigator.GoToAsync(Routes.TodaysMenu, AreaQuery.With(BusinessArea.FastFood));

    [RelayCommand]
    private Task ProductsAsync() => navigator.GoToAsync(Routes.Products,
        AreaQuery.With(BusinessArea.FastFood, (Routes.KindParameter, ProductKind.MenuItems)));

    [RelayCommand]
    private Task ReportsAsync() => navigator.GoToAsync(Routes.Reports, AreaQuery.With(BusinessArea.FastFood));
}
