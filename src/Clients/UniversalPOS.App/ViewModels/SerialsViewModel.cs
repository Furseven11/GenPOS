using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Sync;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>One unit with its history. Units of other stores are read-only.</summary>
public sealed record SerialUnitRow(Guid Id, string Title, string Detail, string? Notice, string Steps, bool CanClaim, bool CanTakeOut, bool CanCheck, string Serial)
{
    public bool HasNotice => Notice is not null;

    public bool HasSteps => Steps.Length > 0;
}

/// <summary>Serial numbers (docs/SPRINT-14.md §1): look up a unit, check the ones sold without a scan, add serials of stock already here.</summary>
public sealed partial class SerialsViewModel(CommandRunner runner, INavigator navigator, ICameraScanner camera, SyncCenter sync) : PageViewModel(runner)
{
    public ObservableCollection<SerialUnitRow> Rows { get; } = [];

    /// <summary>Products with more stock than serials (or the other way round).</summary>
    public ObservableCollection<ListRow> Gaps { get; } = [];

    public bool HasGaps => Gaps.Count > 0;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ResultText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool OnlyToCheck { get; set; }

    [ObservableProperty]
    public partial bool CanAskOthers { get; set; }

    // ---- Adding serials of stock that is already here --------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdding))]
    public partial string? AddTitle { get; set; }

    public bool IsAdding => AddTitle is not null;

    public SerialBox NewSerials { get; } = new();

    private Guid _addProduct;

    partial void OnOnlyToCheckChanged(bool value) => _ = SearchAsync();

    public async Task LoadAsync(string? serial)
    {
        SearchText = serial ?? string.Empty;
        await SearchAsync();
        await LoadGapsAsync();
    }

    public Task ReturnAsync() => SearchAsync();

    private async Task LoadGapsAsync()
    {
        // Staff without stock rights still look serials up; they just don't see this list.
        var (gaps, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().GapsAsync());
        Gaps.Clear();
        foreach (var g in gaps ?? [])
        {
            Gaps.Add(new ListRow(g.ProductId, g.Name, $"{g.Sku} · {Numbers.Quantity(g.OnHand)} in stock, {g.WithSerial} with a serial number"));
        }

        OnPropertyChanged(nameof(HasGaps));
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        var text = SearchText.Trim();
        var toCheck = OnlyToCheck;
        CanAskOthers = false;
        if (await RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().ListAsync(text.Length == 0 ? null : text, null, toCheck, 50)) is not { } units)
        {
            return;
        }

        Rows.Clear();
        foreach (var u in units)
        {
            Rows.Add(Row(u));
        }

        ResultText = units.Count switch
        {
            0 when toCheck => "Nothing to check. Every unit sold was scanned in.",
            0 when text.Length > 0 => "No unit in this branch matches.",
            0 => "No serial numbers yet. Turn them on in a product, then scan units when they arrive.",
            50 => "The newest 50 are shown. Type more to narrow it down.",
            1 => "1 unit",
            _ => $"{units.Count} units",
        };
        CanAskOthers = text.Length > 2 && units.Count == 0 && !toCheck;
    }

    private static SerialUnitRow Row(SerialUnitView u)
    {
        var culture = CultureInfo.CurrentCulture;
        return new SerialUnitRow(u.Id, $"{u.ProductName}", string.Join("\n", new[]
            {
                $"SN {u.Serial}",
                u.StateText + (u.SaleNumber is null ? string.Empty : $" · {u.SaleNumber}") + (u.SoldAtLocal is { } at ? $" · {at.ToString("MMM d, yyyy", culture)}" : string.Empty)
                    + (u.CustomerName is null ? string.Empty : $" · {u.CustomerName}"),
                u.WarrantyText is null ? null : $"Warranty: {u.WarrantyText}",
                u.SupplierName is null ? null : $"From {u.SupplierName}",
            }.Where(x => x is not null)), u.Notice,
            string.Join("\n", u.Steps.Select(s => string.Join(" · ", new[] { s.LocalTime.ToString("MMM d, yyyy", culture), s.What, s.Number, s.Party, s.Note, s.UserName }
                .Where(x => !string.IsNullOrEmpty(x))))),
            u.CanClaim, u.State == SerialState.InStock, u.Notice is not null, u.Serial);
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (await ScanWithCameraAsync(camera, "Scan the serial number") is { } code)
        {
            SearchText = code;
            await SearchAsync();
        }
    }

    [RelayCommand]
    private async Task AskOthersAsync()
    {
        var code = SearchText.Trim();
        if (await RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().FindOnlineAsync(code)) is not { } units)
        {
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        CanAskOthers = false;
        Rows.Clear();
        foreach (var u in units)
        {
            Rows.Add(new SerialUnitRow(Guid.Empty, $"{u.StoreName}: {u.ProductName}", string.Join("\n", new[]
                {
                    $"SN {u.Serial}{(u.Serial2 is null ? string.Empty : " / " + u.Serial2)}",
                    u.State + (u.SaleNumber is null ? string.Empty : $" · {u.SaleNumber}")
                        + (u.SoldAt is { } at ? $" · {at.LocalDateTime.ToString("MMM d, yyyy", culture)}" : string.Empty),
                    (u.WarrantyUntil ?? u.ReplaceUntil) is { } until ? $"Warranty until {until.ToString("MMM d, yyyy", culture)}" : null,
                    u.SupplierName is null ? null : $"From {u.SupplierName}",
                }.Where(x => x is not null)), null,
                string.Join("\n", u.Steps.Select(s => string.Join(" · ", new[] { s.At.LocalDateTime.ToString("MMM d, yyyy", culture), s.What, s.Number, s.Party }
                    .Where(x => !string.IsNullOrEmpty(x))))), u.SaleNumber is not null, false, false, u.Serial));
        }

        ResultText = units.Count == 0 ? "No branch of this business knows this serial number." : "Found in your branches:";
    }

    [RelayCommand]
    private Task ClaimAsync(SerialUnitRow row) => navigator.GoToAsync(Routes.Job, new Dictionary<string, object>
    {
        [Routes.JobParameter] = new JobStart(JobKind.Claim, row.Serial),
    });

    [RelayCommand]
    private async Task TakeOutAsync(SerialUnitRow row)
    {
        var reason = await navigator.PromptAsync("Take off the list", "Why? (e.g. typed wrong). The stock count does not change.", "Take off");
        if (!string.IsNullOrWhiteSpace(reason)
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<SerialHandler>().TakeOutAsync(new TakeOutSerialCommand(row.Id, reason, approvalId))))
        {
            await DoneAsync("Taken off the list.");
        }
    }

    [RelayCommand]
    private async Task CheckAsync(SerialUnitRow row)
    {
        var note = await navigator.PromptAsync("Checked", "What did you find? (optional)", "Mark checked");
        if (note is not null
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<SerialHandler>().CheckAsync(new CheckSerialCommand(row.Id, note, approvalId))))
        {
            await DoneAsync("Marked as checked.");
        }
    }

    private async Task DoneAsync(string message)
    {
        sync.Kick();
        await SearchAsync();
        await LoadGapsAsync();
        Notify.Show(NoticeKind.Success, message);
    }

    [RelayCommand]
    private async Task StartAddAsync(ListRow gap)
    {
        if (await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(gap.Id)) is not { } product)
        {
            return;
        }

        _addProduct = product.Id;
        NewSerials.Open(product.SerialTracking);
        AddTitle = $"Add serial numbers of {product.Name}";
    }

    [RelayCommand]
    private void CloseAdd() => AddTitle = null;

    [RelayCommand]
    private async Task SaveNewAsync()
    {
        var serials = NewSerials.Texts;
        var id = _addProduct;
        var added = await RunAsync((sp, approvalId) => sp.GetRequiredService<SerialHandler>().RegisterAsync(new RegisterSerialsCommand(id, serials, approvalId)));
        if (added > 0)
        {
            AddTitle = null;
            await DoneAsync(added == 1 ? "1 serial number added." : $"{added} serial numbers added.");
        }
    }
}
