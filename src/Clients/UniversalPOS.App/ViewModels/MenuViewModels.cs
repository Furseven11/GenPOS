using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.ViewModels;

/// <summary>A service with a button for each of its modules.</summary>
public sealed partial class ServiceCard(string icon, string title, string key, IReadOnlyList<ToolButton> tools) : ObservableObject
{
    public string Icon { get; } = icon;

    public string Title { get; } = title;

    public string Key { get; } = key;

    public IReadOnlyList<ToolButton> Tools { get; } = tools;

    /// <summary>"8 modules", while it is closed.</summary>
    public string Detail { get; } = $"{tools.Count} modules";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClosed), nameof(ArrowTurn))]
    public partial bool IsOpen { get; set; }

    public bool IsClosed => !IsOpen;

    public double ArrowTurn => IsOpen ? 180 : 0;
}

public sealed record ToolButton(string Icon, string Title, string Route);

/// <summary>
/// Manage on phones and the Z108 (docs/SPRINT-25.md): every service that is on. One is open and shows its own modules, so nobody
/// opens the stock of another service by mistake (docs/SPRINT-39.md). A PC has them in the sidebar.
/// </summary>
public sealed partial class ManageViewModel(AppChrome chrome) : ObservableObject
{
    [ObservableProperty]
    public partial IReadOnlyList<ServiceCard> Services { get; set; } = [];

    public void Load()
    {
        var open = Services.FirstOrDefault(s => s.IsOpen)?.Key ?? chrome.OpenService;
        Services = [.. chrome.Services.Select(s => new ServiceCard(AppChrome.IconOf(s), s.Title, s.Key,
            [.. chrome.ToolsOf(s).Select(t => new ToolButton(AppChrome.IconOf(t.Tool), t.Short, t.Route))]))];
        if ((Services.FirstOrDefault(s => s.Key == open) ?? (Services.Count > 0 ? Services[0] : null)) is { } card)
        {
            card.IsOpen = true;
        }
    }

    /// <summary>Opening one closes the others.</summary>
    [RelayCommand]
    private void Toggle(ServiceCard card)
    {
        var open = !card.IsOpen;
        foreach (var s in Services)
        {
            s.IsOpen = open && s == card;
        }
    }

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
