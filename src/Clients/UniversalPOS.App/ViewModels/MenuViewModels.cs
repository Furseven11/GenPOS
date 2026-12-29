using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.ViewModels;

/// <summary>A service with a button for each of its tools.</summary>
public sealed record ServiceCard(string Icon, string Title, string Route, IReadOnlyList<ToolButton> Tools);

public sealed record ToolButton(string Title, string Route);

/// <summary>Manage on phones and the Z108 (docs/SPRINT-25.md): every service that is on, with its tools. A PC has them in the sidebar.</summary>
public sealed partial class ManageViewModel(AppChrome chrome) : ObservableObject
{
    [ObservableProperty]
    public partial IReadOnlyList<ServiceCard> Services { get; set; } = [];

    public void Load() => Services = [.. chrome.Services.Select(s => new ServiceCard(AppChrome.IconOf(s), s.Title, s.Key,
        [.. chrome.ToolsOf(s).Select(t => new ToolButton(t.Title, t.Route))]))];

    [RelayCommand]
    private Task OpenAsync(string route) => chrome.OpenAsync(route, null);
}

/// <summary>Whole business on phones and the Z108: what every service shares. A PC has it in the sidebar.</summary>
public sealed partial class WholeBusinessViewModel(AppChrome chrome) : ObservableObject
{
    public string PlaceText => chrome.PlaceText;

    public string ProductText => $"{chrome.Name} {chrome.Version} {chrome.By}";

    [ObservableProperty]
    public partial IReadOnlyList<TileSection> Sections { get; set; } = [];

    public void Load()
    {
        OnPropertyChanged(nameof(PlaceText));
        Sections = TileSection.From(("Shared by every service", [.. chrome.WholeItems.Select(i => new Tile(i.Icon, i.Title, i.Detail, i.Route))]));
    }

    [RelayCommand]
    private Task OpenAsync(Tile tile) => chrome.OpenAsync(tile.Route, null);
}
