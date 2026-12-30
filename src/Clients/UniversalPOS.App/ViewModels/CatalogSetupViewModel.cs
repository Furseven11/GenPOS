using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

public sealed record CatalogItemRow(Guid Id, string Title, string Detail, bool IsActive, Guid? ParentId, string? Code, int DecimalPlaces, string Name,
    int Depth = 0, WarrantyTerms? Warranty = null);

/// <summary>Categories, brands and units of measure: list, add, rename, deactivate.</summary>
public sealed partial class CatalogSetupViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<Option> Kinds { get; } =
    [
        new(new Guid("00000000-0000-0000-0000-000000000002"), "Categories"),
        new(new Guid("00000000-0000-0000-0000-000000000003"), "Brands"),
        new(new Guid("00000000-0000-0000-0000-000000000001"), "Units of measure"),
    ];

    /// <summary>The service it was opened from: only its categories and brands are listed. Units are the same everywhere.</summary>
    public BusinessArea? Area { get; set; }

    public ObservableCollection<CatalogItemRow> Items { get; } = [];

    /// <summary>Possible parents when editing a category (top and second level only).</summary>
    public ObservableCollection<Option> Parents { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCategories), nameof(IsUnits), nameof(ShowWarranty))]
    public partial Option? SelectedKind { get; set; }

    public bool IsCategories => Kind == CatalogItemKind.Category;

    public bool IsUnits => Kind == CatalogItemKind.Unit;

    private CatalogItemKind Kind => Kinds.IndexOf(SelectedKind ?? Kinds[0]) switch
    {
        1 => CatalogItemKind.Brand,
        2 => CatalogItemKind.Unit,
        _ => CatalogItemKind.Category,
    };

    [ObservableProperty]
    public partial CatalogItemRow? SelectedItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle), nameof(IsEditing), nameof(ShowWarranty))]
    public partial Guid? EditingId { get; set; }

    public bool IsEditing => EditingId is not null;

    public string FormTitle => EditingId is null ? "Add new" : "Edit selected";

    /// <summary>Warranty of the selected category, for its products that have none of their own (docs/SPRINT-14.md §2).</summary>
    public WarrantyEntry Warranty { get; } = new();

    public bool ShowWarranty => IsCategories && IsEditing && AppChrome.Current?.Modules.Gadgets == true;

    [ObservableProperty]
    public partial string ItemName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ItemCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double DecimalPlaces { get; set; }

    [ObservableProperty]
    public partial Option? SelectedParent { get; set; }

    public Task LoadAsync()
    {
        if (SelectedKind is null)
        {
            SelectedKind = Kinds[0]; // refreshes through OnSelectedKindChanged
            return Task.CompletedTask;
        }

        return RefreshAsync();
    }

    partial void OnSelectedKindChanged(Option? value)
    {
        New();
        _ = RefreshAsync();
    }

    partial void OnSelectedItemChanged(CatalogItemRow? value)
    {
        if (value is null)
        {
            return;
        }

        EditingId = value.Id;
        ItemName = value.Name;
        ItemCode = value.Code ?? string.Empty;
        DecimalPlaces = value.DecimalPlaces;
        Warranty.Show(value.Warranty);
        SelectedParent = Parents.FirstOrDefault(p => p.Id == (value.ParentId ?? Guid.Empty)) ?? Parents.FirstOrDefault();
    }

    private async Task RefreshAsync()
    {
        var (kind, area) = (Kind, Area is { } a && AppChrome.Current?.Businesses.Count > 1 ? a : (BusinessArea?)null);
        var rows = await RunAsync<IReadOnlyList<CatalogItemRow>>(async (sp, _) =>
        {
            var setup = sp.GetRequiredService<CatalogSetupHandler>();
            switch (kind)
            {
                case CatalogItemKind.Unit:
                    return (await setup.ListUnitsAsync()).Select(u => new CatalogItemRow(u.Id, $"{u.Code} — {u.Name}",
                        (u.DecimalPlaces == 0 ? "whole numbers" : $"{u.DecimalPlaces} decimal places") + State(u.IsActive), u.IsActive, null,
                        u.Code, u.DecimalPlaces, u.Name)).ToList();
                case CatalogItemKind.Brand:
                    var brands = area is { } b ? await sp.GetRequiredService<ItemCategories>().BrandsOfAsync(b) : null;
                    return (await setup.ListBrandsAsync()).Where(x => brands?.Contains(x.Id) != false).Select(b => new CatalogItemRow(b.Id, b.Name, State(b.IsActive).TrimStart(' ', '·'),
                        b.IsActive, null, null, 0, b.Name)).ToList();
                default:
                    var categories = await setup.ListCategoriesAsync();
                    var here = area is { } s ? (await sp.GetRequiredService<ItemCategories>().OfServiceAsync(s, all: true)).Select(x => x.Id).ToHashSet() : null;
                    return categories.Where(c => here?.Contains(c.Id) != false).Select(c => new CatalogItemRow(c.Id, c.Path, $"level {c.Depth}{State(c.IsActive)}", c.IsActive, c.ParentId,
                        null, 0, c.Name, c.Depth, c.Warranty)).ToList();
            }
        });
        if (rows is null)
        {
            return;
        }

        Items.Clear();
        foreach (var r in rows)
        {
            Items.Add(r);
        }

        Parents.Clear();
        Parents.Add(Option.None("(top level)"));
        foreach (var r in rows.Where(r => kind == CatalogItemKind.Category && r.IsActive && r.Depth is > 0 and < 3))
        {
            Parents.Add(new Option(r.Id, r.Title));
        }

        SelectedParent ??= Parents[0];
    }

    private static string State(bool active) => active ? string.Empty : " · inactive";

    [RelayCommand]
    private void New()
    {
        SelectedItem = null;
        EditingId = null;
        ItemName = ItemCode = string.Empty;
        DecimalPlaces = 0;
        SelectedParent = Parents.FirstOrDefault();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var kind = Kind;
        var id = EditingId;
        var name = ItemName;
        var code = ItemCode;
        var decimals = (int)DecimalPlaces;
        var parent = SelectedParent?.IdOrNull;
        if (!Warranty.TryRead(out var days, out var months, out var by) && ShowWarranty)
        {
            ErrorMessage = "Type the warranty days and months as whole numbers, or leave them blank.";
            return;
        }

        var warranty = ShowWarranty;
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            var setup = sp.GetRequiredService<CatalogSetupHandler>();
            switch (kind)
            {
                case CatalogItemKind.Unit:
                    await setup.SaveUnitAsync(new SaveUnitCommand(id, code, name, decimals, approvalId));
                    break;
                case CatalogItemKind.Brand:
                    await setup.SaveBrandAsync(new SaveBrandCommand(id, name, approvalId));
                    break;
                default:
                    await setup.SaveCategoryAsync(new SaveCategoryCommand(id, name, parent, approvalId, Area));
                    if (warranty && id is { } category)
                    {
                        await setup.SetCategoryWarrantyAsync(new SetCategoryWarrantyCommand(category, days, months, by, approvalId));
                    }

                    break;
            }
        });
        if (ok)
        {
            New();
            await RefreshAsync();
            Notify.Show(NoticeKind.Success, "Saved.");
        }
    }

    [RelayCommand]
    private async Task ToggleActiveAsync()
    {
        if (SelectedItem is not { } row)
        {
            return;
        }

        var active = !row.IsActive;
        if (!active && !await navigator.ConfirmAsync("Deactivate", $"Hide {row.Title} from new products? Existing products keep it."))
        {
            return;
        }

        var kind = Kind;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<CatalogSetupHandler>().SetActiveAsync(
                new SetCatalogItemActiveCommand(kind, row.Id, active, approvalId))))
        {
            New();
            await RefreshAsync();
        }
    }
}
