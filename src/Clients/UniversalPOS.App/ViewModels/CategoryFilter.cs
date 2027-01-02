using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// The category buttons above a list of items (docs/SPRINT-25.md): "All" and the categories that the service really uses.
/// One on every screen where people look for an item; <c>Controls/CategoryBar</c> draws it, and a list with a filter panel (Stock on a
/// phone) offers the same categories as checkboxes, where more than one can be on.
/// </summary>
/// <param name="changed">Runs when another category is tapped.</param>
public sealed partial class CategoryFilter(Func<Task> changed) : ObservableObject
{
    public ObservableCollection<ChipRow> Chips { get; } = [];

    /// <summary>With one category there is nothing to choose.</summary>
    public bool HasChips => Chips.Count > 2;

    /// <summary>The categories without "All", for checkboxes.</summary>
    public IEnumerable<ChipRow> Choices => Chips.Skip(1);

    /// <summary>All that are on; empty = every category.</summary>
    public IReadOnlyCollection<Guid> SelectedIds => [.. Chips.Where(c => c.IsSelected && c.Id is not null).Select(c => c.Id!.Value)];

    /// <summary>Null = all; <see cref="CategoryTree.NoCategory"/> = items without one.</summary>
    public Guid? SelectedId => Chips.FirstOrDefault(c => c.IsSelected)?.Id;

    /// <summary>Reads the categories again and keeps the one that was chosen while it still has items.</summary>
    public async Task LoadAsync(CommandRunner runner, BusinessArea? area, ProductKind kind = ProductKind.Any, bool stockOnly = false)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var (list, _) = await runner.RunAsync((sp, _) => sp.GetRequiredService<ItemCategories>().ListAsync(area, kind, stockOnly));
        if (list is not null)
        {
            Show(list);
        }
    }

    /// <summary>The items of the chosen category, for a list that is already on screen; null = all of them.</summary>
    public async Task<IReadOnlySet<Guid>?> ItemsAsync(CommandRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        return SelectedId is { } id ? (await runner.RunAsync((sp, _) => sp.GetRequiredService<ItemCategories>().ItemsOfAsync(id))).Item1 : null;
    }

    public void Show(IReadOnlyList<ItemCategory> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        if (Chips.Skip(1).Select(c => (c.Id, c.Title)).SequenceEqual(categories.Select(c => ((Guid?)c.Id, c.Name))))
        {
            return;
        }

        var chosen = SelectedIds.Where(id => categories.Any(c => c.Id == id)).ToHashSet();
        Chips.Clear();
        Chips.Add(new ChipRow(null, "All", chosen.Count == 0));
        foreach (var category in categories)
        {
            Chips.Add(new ChipRow(category.Id, category.Name, chosen.Contains(category.Id)));
        }

        OnPropertyChanged(nameof(HasChips));
        OnPropertyChanged(nameof(Choices));
    }

    /// <summary>Turns one on or off and leaves the others as they are; with none on, all of them show.</summary>
    [RelayCommand]
    private async Task ToggleAsync(ChipRow? chip)
    {
        if (chip?.Id is null)
        {
            return;
        }

        chip.IsSelected = !chip.IsSelected;
        Chips[0].IsSelected = Choices.All(c => !c.IsSelected);
        await changed();
    }

    /// <summary>Back to every category, without reading the list again.</summary>
    public void Clear()
    {
        foreach (var chip in Chips)
        {
            chip.IsSelected = chip.Id is null;
        }
    }

    [RelayCommand]
    private async Task PickAsync(ChipRow? chip)
    {
        if (chip is null)
        {
            return;
        }

        foreach (var c in Chips)
        {
            c.IsSelected = c == chip;
        }

        await changed();
    }
}
