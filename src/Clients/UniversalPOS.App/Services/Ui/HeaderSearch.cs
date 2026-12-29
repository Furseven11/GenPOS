using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.Application.Search;

namespace UniversalPOS.App.Services.Ui;

/// <summary>One line in the header search results.</summary>
public sealed record HeaderSearchRow(SearchHit Hit)
{
    public string Icon => Hit.Kind switch
    {
        SearchHitKind.Product => Icons.Products,
        SearchHitKind.Customer => Icons.Customers,
        SearchHitKind.Supplier => Icons.Suppliers,
        SearchHitKind.Service => Icons.EWallet,
        SearchHitKind.Setting => Icons.Settings,
        _ => Symbols.ChevronRight,
    };

    public string Title => Hit.Title;

    public string Detail => Hit.Detail;
}

/// <summary>
/// State of the search box in the app header (one per screen): typing searches screens, settings, products,
/// customers, suppliers and e-wallet services; Enter opens the first result, or the product whose barcode was scanned.
/// The search itself is <see cref="AppSearchHandler"/> in the Application layer.
/// </summary>
public sealed partial class HeaderSearch(CommandRunner runner, Func<string, IDictionary<string, object>?, Task> open) : ObservableObject
{
    private const int DelayMs = 250;

    private CancellationTokenSource? _pending;

    public ObservableCollection<HeaderSearchRow> Results { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    /// <summary>The results panel is showing (results, or "nothing found").</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasMessage { get; set; }

    public bool HasQuery => Query.Length > 0;

    partial void OnQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasQuery));
        _ = SearchSoonAsync(value);
    }

    private async Task SearchSoonAsync(string text)
    {
        _pending?.Cancel();
        if (string.IsNullOrWhiteSpace(text))
        {
            Close();
            return;
        }

        var cts = _pending = new CancellationTokenSource();
        try
        {
            await Task.Delay(DelayMs, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        var (hits, error) = await runner.RunAsync((sp, _) => sp.GetRequiredService<AppSearchHandler>().SearchAsync(text, cts.Token));
        if (cts.IsCancellationRequested || !string.Equals(text, Query, StringComparison.Ordinal))
        {
            return;
        }

        Show(hits ?? [], error);
    }

    private void Show(IReadOnlyList<SearchHit> hits, string? error)
    {
        Results.Clear();
        foreach (var hit in hits)
        {
            Results.Add(new HeaderSearchRow(hit));
        }

        Message = error ?? (hits.Count == 0 ? $"Nothing found for \"{Query.Trim()}\"." : string.Empty);
        HasMessage = Message.Length > 0;
        IsOpen = true;
    }

    /// <summary>Enter: a scanned barcode opens its product; otherwise the first result opens.</summary>
    [RelayCommand]
    private async Task SubmitAsync()
    {
        var text = Query;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _pending?.Cancel();
        var (barcode, _) = await runner.RunAsync((sp, _) => sp.GetRequiredService<AppSearchHandler>().FindBarcodeAsync(text));
        if (barcode is not null)
        {
            await OpenHitAsync(barcode);
            return;
        }

        var (hits, error) = await runner.RunAsync((sp, _) => sp.GetRequiredService<AppSearchHandler>().SearchAsync(text));
        if (hits is { Count: > 0 })
        {
            await OpenHitAsync(hits[0]);
            return;
        }

        Show(hits ?? [], error);
    }

    [RelayCommand]
    private Task OpenAsync(HeaderSearchRow? row) => row is null ? Task.CompletedTask : OpenHitAsync(row.Hit);

    [RelayCommand]
    private void Clear()
    {
        Query = string.Empty;
        Close();
    }

    public void Close()
    {
        _pending?.Cancel();
        IsOpen = false;
        Results.Clear();
        HasMessage = false;
    }

    private async Task OpenHitAsync(SearchHit hit)
    {
        Query = string.Empty;
        Close();
        IDictionary<string, object>? parameters = null;
        if (hit.Id is { } id)
        {
            parameters = new Dictionary<string, object> { [Routes.IdParameter] = id };
        }
        else if (hit.Mode is { } mode)
        {
            parameters = new Dictionary<string, object> { [mode == Routes.CountMode ? Routes.ModeParameter : Routes.TypeParameter] = mode };
        }

        await open(hit.Destination, parameters);
    }
}
