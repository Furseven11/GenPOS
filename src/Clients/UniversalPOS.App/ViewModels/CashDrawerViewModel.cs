using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>One bill or coin in the closing count.</summary>
public sealed partial class CountRow(decimal denomination, Action changed) : ObservableObject
{
    public decimal Denomination { get; } = denomination;

    public string Label => Denomination >= 1 ? Numbers.Money(Denomination).Replace(".00", string.Empty, StringComparison.Ordinal) : Numbers.Money(Denomination);

    [ObservableProperty]
    public partial string Quantity { get; set; } = string.Empty;

    public int Count => int.TryParse(Quantity, NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n > 0 ? n : 0;

    partial void OnQuantityChanged(string value) => changed();
}

public sealed record CashMoveRow(ShiftMovementRow Row)
{
    public string Title => $"{Row.Kind} {Numbers.Money(Math.Abs(Row.Amount))} · {Row.Reason}";

    public string Detail => $"{Row.LocalTime:h:mm tt} · {Row.Number} · {Row.UserName}" + (Row.Note is null ? string.Empty : $" · {Row.Note}");
}

/// <summary>
/// The terminal's cash drawer: open a shift with the starting cash, cash in and out, open the drawer without a sale,
/// "X so far", and close the shift with a (blind) count of bills and coins. Settings for managers at the bottom.
/// </summary>
public sealed partial class CashDrawerViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session,
    IPrinterSettingsStore printerSettings, IReceiptPrinterService printer, ILogger<CashDrawerViewModel> logger) : PageViewModel(runner)
{
    private CashSettings _settings = CashSettings.Default;
    private ReceiptDocument? _lastDocument;

    public IReadOnlyList<string> Reasons { get; } = ["Change fund", "Pickup", "Expense", "Other"];

    public ObservableCollection<CashMoveRow> Moves { get; } = [];

    public ObservableCollection<CountRow> CountRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClosed))]
    public partial bool IsOpen { get; set; }

    public bool IsClosed => !IsOpen;

    [ObservableProperty]
    public partial string ShiftTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ShiftDetail { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissedZ))]
    public partial string? MissedZ { get; set; }

    public bool HasMissedZ => MissedZ is not null;

    [ObservableProperty]
    public partial string StartingFund { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MoveAmount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MoveReason { get; set; } = "Pickup";

    [ObservableProperty]
    public partial string MoveNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CountTotalText { get; set; } = Numbers.Money(0);

    /// <summary>Count by total only (no bills and coins).</summary>
    [ObservableProperty]
    public partial string CountTotal { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial string? PreviewText { get; set; }

    public bool HasPreview => PreviewText is not null;

    [ObservableProperty]
    public partial string OverShortReason { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DocumentText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrintError))]
    public partial string? PrintError { get; set; }

    public bool HasPrintError => PrintError is not null;

    // Settings (managers).
    [ObservableProperty]
    public partial bool CanEditSettings { get; set; }

    [ObservableProperty]
    public partial bool ShiftRequired { get; set; }

    [ObservableProperty]
    public partial bool BlindCount { get; set; }

    [ObservableProperty]
    public partial string VarianceThreshold { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DefaultStartingFund { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Denominations { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        CanEditSettings = session.Current?.Has(Permissions.SettingsEdit) == true;
        var status = await RunAsync((sp, _) => sp.GetRequiredService<ShiftHandler>().GetStatusAsync());
        if (status is null)
        {
            return;
        }

        Show(status);
    }

    private void Show(ShiftStatus status)
    {
        _settings = status.Settings;
        MissedZ = status.MissedZ;
        IsOpen = status.Open is not null;
        Moves.Clear();
        PreviewText = null;
        OverShortReason = string.Empty;
        if (status.Open is { } s)
        {
            ShiftTitle = $"Shift {s.Number} open";
            ShiftDetail = $"Opened by {s.OpenedByName} at {s.OpenedAtLocal:MMM d, h:mm tt} · starting cash {Numbers.Money(s.StartingFund)}"
                          + $"\n{s.SalesCount} cash sale(s) {Numbers.Money(s.Sales)}"
                          + (_settings.BlindCount ? string.Empty : $" · expected in drawer {Numbers.Money(s.Expected)}");
            foreach (var m in s.CashMoves)
            {
                Moves.Add(new CashMoveRow(m));
            }
        }
        else
        {
            ShiftTitle = "No shift open";
            ShiftDetail = _settings.ShiftRequired
                ? "Count the starting cash in the drawer and open a shift before selling."
                : "Shifts are optional on this terminal; open one to count the drawer at the end.";
            StartingFund = Numbers.Quantity(_settings.DefaultStartingFund);
        }

        CountRows.Clear();
        foreach (var d in _settings.Denominations)
        {
            CountRows.Add(new CountRow(d, UpdateCountTotal));
        }

        CountTotal = string.Empty;
        UpdateCountTotal();
        ShiftRequired = _settings.ShiftRequired;
        BlindCount = _settings.BlindCount;
        VarianceThreshold = Numbers.Quantity(_settings.VarianceThreshold);
        DefaultStartingFund = Numbers.Quantity(_settings.DefaultStartingFund);
        Denominations = string.Join(", ", _settings.Denominations.Select(Numbers.Quantity));
    }

    private void UpdateCountTotal()
    {
        PreviewText = null;
        CountTotalText = Numbers.Money(CountRows.Sum(r => r.Denomination * r.Count));
    }

    partial void OnCountTotalChanged(string value) => PreviewText = null;

    private CountInput? Count()
    {
        var lines = CountRows.Where(r => r.Count > 0).Select(r => new CashCountLine(r.Denomination, r.Count)).ToList();
        if (lines.Count > 0)
        {
            return new CountInput(lines, null);
        }

        if (Numbers.TryParse(CountTotal, out var total) && total >= 0)
        {
            return new CountInput(null, total);
        }

        ErrorMessage = "Count the bills and coins, or enter the total counted.";
        return null;
    }

    [RelayCommand]
    private async Task OpenShiftAsync()
    {
        if (!Numbers.TryParse(StartingFund, out var fund) || fund < 0)
        {
            ErrorMessage = "Enter the starting cash in the drawer.";
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ShiftHandler>().OpenAsync(new OpenShiftCommand(fund, approvalId))) is not null)
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Shift opened. You can sell now.");
        }
    }

    private static CashReason ReasonOf(string text) => text switch
    {
        "Change fund" => CashReason.ChangeFund,
        "Pickup" => CashReason.Pickup,
        "Expense" => CashReason.Expense,
        _ => CashReason.Other,
    };

    [RelayCommand]
    private Task CashInAsync() => MoveAsync(true);

    [RelayCommand]
    private Task CashOutAsync() => MoveAsync(false);

    private async Task MoveAsync(bool cashIn)
    {
        if (!Numbers.TryParse(MoveAmount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Enter the amount.";
            return;
        }

        var reason = ReasonOf(MoveReason);
        if (cashIn && reason is CashReason.Pickup or CashReason.Expense)
        {
            reason = CashReason.ChangeFund;
        }

        var note = string.IsNullOrWhiteSpace(MoveNote) ? null : MoveNote.Trim();
        var width = printerSettings.Get().PaperWidth;
        var slip = await RunAsync((sp, approvalId) => sp.GetRequiredService<ShiftHandler>().CashMoveAsync(
            new CashMoveCommand(cashIn, reason, amount, note, approvalId), width));
        if (slip is null)
        {
            return;
        }

        MoveAmount = string.Empty;
        MoveNote = string.Empty;
        await PrintAsync(slip.Slip, openDrawer: true);
        await LoadAsync();
        Notify.Show(NoticeKind.Success, $"{(cashIn ? "Cash in" : "Cash out")} {Numbers.Money(amount)} recorded ({slip.Number}).");
    }

    [RelayCommand]
    private async Task NoSaleAsync()
    {
        var reason = await navigator.PromptAsync("Open the drawer", "Why is the drawer opened? (no sale, recorded)", "Open", 200);
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var slip = await RunAsync((sp, approvalId) => sp.GetRequiredService<ShiftHandler>().NoSaleAsync(new NoSaleCommand(reason.Trim(), approvalId), width));
        if (slip is null)
        {
            return;
        }

        await PrintAsync(slip.Slip, openDrawer: true);
        await LoadAsync();
        Notify.Show(NoticeKind.Success, $"Drawer opened ({slip.Number}).");
    }

    [RelayCommand]
    private async Task XSoFarAsync()
    {
        var width = printerSettings.Get().PaperWidth;
        var doc = await RunAsync((sp, approvalId) => sp.GetRequiredService<ShiftHandler>().XReadingAsync(width, approvalId));
        if (doc is not null)
        {
            await PrintAsync(doc, openDrawer: false);
        }
    }

    [RelayCommand]
    private async Task CheckCountAsync()
    {
        if (Count() is not { } count)
        {
            return;
        }

        var p = await RunAsync((sp, _) => sp.GetRequiredService<ShiftHandler>().PreviewCloseAsync(count));
        if (p is null)
        {
            return;
        }

        PreviewText = $"Counted {Numbers.Money(p.Counted)} · expected {Numbers.Money(p.Expected)} · "
                      + (p.OverShort == 0 ? "exact" : p.OverShort < 0 ? $"SHORT {Numbers.Money(-p.OverShort)}" : $"OVER {Numbers.Money(p.OverShort)}")
                      + (p.NeedsReason ? "\nEnter the reason below." : string.Empty)
                      + (p.NeedsManager ? $"\nMore than {Numbers.Money(_settings.VarianceThreshold)} off: a manager approves the close." : string.Empty);
    }

    [RelayCommand]
    private async Task CloseShiftAsync()
    {
        if (Count() is not { } count)
        {
            return;
        }

        if (PreviewText is null)
        {
            await CheckCountAsync();
            return;
        }

        var reason = string.IsNullOrWhiteSpace(OverShortReason) ? null : OverShortReason.Trim();
        if (!await navigator.ConfirmAsync("Close shift", $"Close the shift with {Numbers.Money(count.Counted)} counted? This prints the X-reading.",
                "Close shift", "Cancel"))
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<ShiftHandler>().CloseAsync(new CloseShiftCommand(count, reason, approvalId), width));
        if (result is null)
        {
            return;
        }

        await PrintAsync(result.XReading, openDrawer: false);
        await LoadAsync();
        InfoMessage = $"Shift {result.ShiftNumber} closed · "
                      + (result.OverShort == 0 ? "cash exact." : result.OverShort < 0 ? $"short {Numbers.Money(-result.OverShort)}." : $"over {Numbers.Money(result.OverShort)}.");
    }

    [RelayCommand]
    private Task PrintAgainAsync() => _lastDocument is null ? Task.CompletedTask : PrintAsync(_lastDocument, openDrawer: false);

    [RelayCommand]
    private Task OpenReadingsAsync() => navigator.GoToAsync(Routes.Readings);

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (!Numbers.TryParse(VarianceThreshold, out var threshold) || !Numbers.TryParse(DefaultStartingFund, out var fund))
        {
            ErrorMessage = "Enter the over/short limit and the starting cash as numbers.";
            return;
        }

        var denominations = new List<decimal>();
        foreach (var part in Denominations.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Numbers.TryParse(part, out var d))
            {
                ErrorMessage = $"\"{part}\" is not a bill or coin amount.";
                return;
            }

            denominations.Add(d);
        }

        var settings = _settings with
        {
            ShiftRequired = ShiftRequired,
            BlindCount = BlindCount,
            VarianceThreshold = threshold,
            DefaultStartingFund = fund,
            Denominations = denominations.OrderByDescending(d => d).ToList(),
        };
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ShiftHandler>().SaveSettingsAsync(new SaveCashSettingsCommand(settings, approvalId))))
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Cash settings saved.");
        }
    }

    /// <summary>Shows the document and prints it; a printer failure never undoes what was recorded.</summary>
    private async Task PrintAsync(ReceiptDocument document, bool openDrawer)
    {
        _lastDocument = document;
        DocumentText = string.Join('\n', ReceiptBuilder.ToText(document));
        PrintError = null;
        try
        {
            if (openDrawer)
            {
                await printer.OpenCashDrawerAsync();
            }

            await printer.PrintReceiptAsync(document);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Cash document printing failed");
            PrintError = "The printer did not respond. Check it and tap Print again.";
        }
    }
}
