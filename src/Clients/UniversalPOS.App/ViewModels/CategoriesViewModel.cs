using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>One category in the list of a service.</summary>
public sealed record CategoryRow(ServiceCategory Category, string Detail)
{
    public string Title => Category.Path;

    public string Count => Category.Items == 1 ? "1 item" : $"{Category.Items} items";
}

/// <summary>
/// The Categories module of a service (docs/SPRINT-39.md): only the ones it uses. A category made here shows here; a name another
/// service already has becomes one category for both. Brands and units are on their own screen.
/// </summary>
public sealed partial class CategoriesViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public BusinessArea Area { get; set; } = BusinessArea.Store;

    public ObservableCollection<CategoryRow> Rows { get; } = [];

    /// <summary>What a sub-category can be put in: the first and second level.</summary>
    public ObservableCollection<Option> Parents { get; } = [];

    [ObservableProperty]
    public partial bool NoRows { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle), nameof(SharedText), nameof(IsShared), nameof(CanHide))]
    public partial CategoryRow? Editing { get; set; }

    /// <summary>The form is open, for a new category or the tapped one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAdd))]
    public partial bool FormOpen { get; set; }

    public bool ShowAdd => !FormOpen;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? Parent { get; set; }

    public string Title => BusinessAreas.Title(Area);

    public string FormTitle => Editing is null ? "New category" : "Change category";

    public bool IsShared => Editing is { Category.Others: not BusinessArea.None };

    public string SharedText => Editing is { } e ? $"Also used in {Names(e.Category.Others)}: a new name shows there too." : string.Empty;

    public bool CanHide => Editing is not null;

    private static string Names(BusinessArea areas) => string.Join(", ", BusinessAreas.Each(areas).Select(BusinessAreas.Title));

    public async Task LoadAsync()
    {
        var area = Area;
        var list = await RunAsync((sp, _) => sp.GetRequiredService<ItemCategories>().OfServiceAsync(area));
        if (list is null)
        {
            return;
        }

        var several = AppChrome.Current?.Businesses.Count > 1;
        Rows.Clear();
        foreach (var c in list)
        {
            Rows.Add(new CategoryRow(c, !several ? string.Empty : c.Others == BusinessArea.None ? $"Only in {Title}" : $"Also in {Names(c.Others)}"));
        }

        NoRows = Rows.Count == 0;
        Parents.Clear();
        Parents.Add(Option.None("Not inside another"));
        foreach (var c in list.Where(c => c.Depth < Category.MaxDepth))
        {
            Parents.Add(new Option(c.Id, c.Path));
        }
    }

    [RelayCommand]
    private void Add() => Open(null);

    [RelayCommand]
    private void Edit(CategoryRow row) => Open(row);

    private void Open(CategoryRow? row)
    {
        ErrorMessage = null;
        Editing = row;
        Name = row?.Category.Name ?? string.Empty;
        var path = row is null || !row.Category.Path.Contains(" › ", StringComparison.Ordinal) ? null : row.Category.Path[..row.Category.Path.LastIndexOf(" › ", StringComparison.Ordinal)];
        Parent = Parents.FirstOrDefault(p => path is not null && p.Title == path) ?? Parents.FirstOrDefault();
        FormOpen = true;
    }

    [RelayCommand]
    private void Close()
    {
        FormOpen = false;
        Editing = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            ErrorMessage = "Type the name of the category.";
            return;
        }

        var (id, name, parent, area) = (Editing?.Category.Id, Name.Trim(), Parent?.IdOrNull, Area);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<CatalogSetupHandler>().SaveCategoryAsync(new SaveCategoryCommand(id, name, parent, approvalId, area))) == Guid.Empty)
        {
            return;
        }

        Close();
        await LoadAsync();
        Notify.Show(NoticeKind.Success, id is null ? $"{name} is now in {Title}." : "Category saved.");
    }

    [RelayCommand]
    private async Task HideAsync()
    {
        if (Editing is not { Category: var c }
            || !await navigator.ConfirmAsync("Hide category", $"Hide {c.Name}{(c.Others == BusinessArea.None ? string.Empty : $" here and in {Names(c.Others)}")}? Its products keep it."))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<CatalogSetupHandler>().SetActiveAsync(new SetCatalogItemActiveCommand(CatalogItemKind.Category, c.Id, false, approvalId))))
        {
            Close();
            await LoadAsync();
        }
    }

    [RelayCommand]
    private Task BrandsAsync() => navigator.GoToAsync(Routes.CatalogSetup, AreaQuery.With(Area));
}
