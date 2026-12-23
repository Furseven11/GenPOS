using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.ViewModels;

/// <param name="Alert">What needs attention ("Open 34 days"); null when nothing does.</param>
public sealed record RecordRow(Guid Id, string Title, string Detail, string? Alert = null)
{
    public bool HasAlert => Alert is not null;
}

/// <summary>A searchable list of open records with a switch for the finished ones (claims, quotations, reservations).</summary>
public abstract partial class RecordListViewModel(CommandRunner runner, INavigator navigator, string route) : PageViewModel(runner)
{
    protected INavigator Navigator { get; } = navigator;

    public ObservableCollection<RecordRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowFinished { get; set; }

    [ObservableProperty]
    public partial RecordRow? Selected { get; set; }

    partial void OnShowFinishedChanged(bool value) => _ = LoadAsync();

    protected abstract Task<IReadOnlyList<RecordRow>?> ReadAsync(string? text, bool openOnly);

    [RelayCommand]
    public async Task LoadAsync()
    {
        Selected = null;
        var text = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
        if (await ReadAsync(text, !ShowFinished) is not { } rows)
        {
            return;
        }

        Rows.Clear();
        foreach (var r in rows)
        {
            Rows.Add(r);
        }
    }

    [RelayCommand]
    private Task OpenSelectedAsync() =>
        Selected is { } row ? Navigator.GoToAsync(route, new Dictionary<string, object> { [Routes.IdParameter] = row.Id }) : Task.CompletedTask;
}
