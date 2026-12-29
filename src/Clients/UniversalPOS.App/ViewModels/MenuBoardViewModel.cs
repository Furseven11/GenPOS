using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.App.ViewModels;

/// <summary>One category while the owner arranges the board.</summary>
public sealed partial class BoardCategoryEditor(Guid id, string name) : ObservableObject
{
    public Guid Id { get; } = id;

    public ObservableCollection<FoodProductRef> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string Name { get; set; } = name;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string Title => $"{Name} · {Items.Count}";

    public void CountChanged() => OnPropertyChanged(nameof(Title));
}

/// <summary>
/// The menu board of the fast order screen (docs/SPRINT-12.md §2): categories and items in the order the owner gives them.
/// Nothing is saved until Save; the board never re-sorts by itself.
/// </summary>
public sealed partial class MenuBoardViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private FastFoodSettings _settings = FastFoodSettings.Default;
    private bool _loaded;

    public ObservableCollection<BoardCategoryEditor> Categories { get; } = [];

    /// <summary>The product categories above "Tap an item to add it"; <see cref="Categories"/> are the board's own.</summary>
    public CategoryFilter Filter => field ??= new(FindAsync);

    /// <summary>Products found for "Add items": not in the chosen category yet.</summary>
    public ObservableCollection<FoodProductRef> Found { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent))]
    public partial BoardCategoryEditor? Current { get; set; }

    public bool HasCurrent => Current is not null;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    public partial bool IsChanged { get; set; }

    public string StateText => IsChanged ? "Not saved yet" : "Saved";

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
            if (!settings.IsArranged)
            {
                // Start from what the cashier sees now, so arranging is moving things, not typing them.
                var board = await handler.BoardAsync();
                return (settings, Board: board.Categories.Take(FastFoodSettings.MaxCategories)
                    .Select(c => (Id: Guid.CreateVersion7(), Name: Short(c.Name), Items: c.Tiles.Take(FastCategory.MaxItems).Select(t => new FoodProductRef(t.ProductId, t.Sku, t.Name)).ToList())).ToList());
            }

            var ids = settings.BoardList.SelectMany(c => c.ProductIds).Distinct().ToList();
            var refs = (await sp.GetRequiredService<FoodHandler>().ProductsAsync(ids)).ToDictionary(p => p.Id);
            return (settings, Board: settings.BoardList.Select(c => (c.Id, c.Name, Items: c.ProductIds.Where(refs.ContainsKey).Select(i => refs[i]).ToList())).ToList());
        });
        if (loaded.settings is null)
        {
            return;
        }

        _loaded = true;
        _settings = loaded.settings;
        Categories.Clear();
        foreach (var (id, name, items) in loaded.Board)
        {
            var editor = new BoardCategoryEditor(id, name);
            foreach (var i in items)
            {
                editor.Items.Add(i);
            }

            editor.CountChanged();
            Categories.Add(editor);
        }

        IsChanged = !_settings.IsArranged && Categories.Count > 0;
        Select(Categories.FirstOrDefault());
        await Filter.LoadAsync(Runner, null);
        await FindAsync();
    }

    private static string Short(string name) => name.Length > FastCategory.NameMaxLength ? name[..FastCategory.NameMaxLength].Trim() : name;

    [RelayCommand]
    private void Select(BoardCategoryEditor? category)
    {
        Current = category;
        foreach (var c in Categories)
        {
            c.IsSelected = c == category;
        }
    }

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        var name = await navigator.PromptAsync("New category", "For example Favorites, Burgers or Coffee", "Add", FastCategory.NameMaxLength);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var editor = new BoardCategoryEditor(Guid.CreateVersion7(), name.Trim());
        Categories.Add(editor);
        IsChanged = true;
        Select(editor);
    }

    [RelayCommand]
    private async Task RenameAsync()
    {
        if (Current is { } c && await navigator.PromptAsync("Rename category", $"New name for {c.Name}", "OK", FastCategory.NameMaxLength) is { } name
            && !string.IsNullOrWhiteSpace(name))
        {
            c.Name = name.Trim();
            IsChanged = true;
        }
    }

    [RelayCommand]
    private async Task RemoveCategoryAsync()
    {
        if (Current is not { } c || !await navigator.ConfirmAsync("Remove category", $"Take {c.Name} off the board? The products themselves stay."))
        {
            return;
        }

        var at = Categories.IndexOf(c);
        Categories.Remove(c);
        IsChanged = true;
        Select(Categories.Count == 0 ? null : Categories[Math.Min(at, Categories.Count - 1)]);
    }

    [RelayCommand]
    private void CategoryUp() => Move(Categories, Current, -1);

    [RelayCommand]
    private void CategoryDown() => Move(Categories, Current, 1);

    [RelayCommand]
    private void ItemUp(FoodProductRef? item) => Move(Current?.Items, item, -1);

    [RelayCommand]
    private void ItemDown(FoodProductRef? item) => Move(Current?.Items, item, 1);

    private void Move<T>(ObservableCollection<T>? list, T? item, int by)
        where T : class
    {
        if (list is null || item is null)
        {
            return;
        }

        var from = list.IndexOf(item);
        var to = from + by;
        if (from < 0 || to < 0 || to >= list.Count)
        {
            return;
        }

        list.Move(from, to);
        IsChanged = true;
    }

    [RelayCommand]
    private void RemoveItem(FoodProductRef? item)
    {
        if (item is not null && Current?.Items.Remove(item) == true)
        {
            Current.CountChanged();
            IsChanged = true;
        }
    }

    [RelayCommand]
    private async Task FindAsync()
    {
        var (text, category) = (SearchText, Filter.SelectedId);
        var (rows, error) = await Runner.RunAsync(async (sp, _) =>
            await sp.GetRequiredService<FastFoodHandler>().FindItemsAsync(text,
                categoryIds: category is { } id ? await sp.GetRequiredService<ItemCategories>().WithSubcategoriesAsync(id) : null));
        if (rows is null)
        {
            ErrorMessage = error;
            return;
        }

        Found.Clear();
        foreach (var r in rows)
        {
            Found.Add(r);
        }
    }

    [RelayCommand]
    private void AddItem(FoodProductRef? item)
    {
        ErrorMessage = null;
        if (item is null)
        {
            return;
        }

        if (Current is not { } c)
        {
            ErrorMessage = "Add a category first, for example Favorites.";
            return;
        }

        if (c.Items.Any(i => i.Id == item.Id))
        {
            Notify.Show(NoticeKind.Info, $"{item.Name} is already in {c.Name}.");
            return;
        }

        c.Items.Add(item);
        c.CountChanged();
        IsChanged = true;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var changed = _settings with { Board = Categories.Select(c => new FastCategory(c.Id, c.Name, c.Items.Select(i => i.Id).ToList())).ToList() };
        if (!await RunAsync((sp, approvalId) => sp.GetRequiredService<FastFoodHandler>().SaveSettingsAsync(new SaveFastFoodCommand(changed, approvalId))))
        {
            return;
        }

        _settings = changed;
        IsChanged = false;
        Notify.Show(NoticeKind.Success, "The order screen shows it this way from now on.", "Menu board saved");
    }

    /// <summary>Asks before leaving with changes; true when the page may close.</summary>
    [RelayCommand]
    private async Task CloseAsync()
    {
        if (!IsChanged || await navigator.ConfirmAsync("Menu board", "Leave without saving the changes?"))
        {
            await navigator.BackAsync();
        }
    }
}
