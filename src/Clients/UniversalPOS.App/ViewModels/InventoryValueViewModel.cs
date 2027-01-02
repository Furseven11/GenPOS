using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item of the report, ready to show. A dash means nothing to say, as in the table on the portal.</summary>
public sealed class InventoryValueRowView(InventoryValueRow row, bool showsCost)
{
    private const string None = "—";

    public string Name => row.Name;

    public string Detail => row.Unit is { } unit ? $"{row.Sku} · {unit}" : row.Sku;

    public bool IsOut => row.IsOut;

    public bool IsNotOut => !row.IsOut;

    public string Beginning => Amount(row.Beginning);

    public string Added => Amount(row.Added);

    public string Sold => Amount(row.Sold);

    public string OutReturn => row.OutReturn == 0 ? None : Signed(row.OutReturn);

    public string Ending => Amount(row.Ending);

    public string Actual => row.Actual is { } actual ? Amount(actual) : None;

    public string Variance => row.Variance is { } variance ? Signed(variance) : None;

    public bool IsShort => row.Variance < 0;

    public bool ShowsCost => showsCost;

    public bool HasNoCost => row.Cost is null;

    public string Cost => row.Cost is { } cost ? InventoryValueViewModel.Peso(cost) : "No cost";

    public string Value => InventoryValueViewModel.Peso(row.Value);

    public bool Matches(string words) => row.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase) || row.Sku.Contains(words, StringComparison.OrdinalIgnoreCase);

    private static string Amount(decimal quantity) => quantity.ToString("#,0.###", CultureInfo.CurrentCulture);

    private static string Signed(decimal quantity) => (quantity > 0 ? "+" : string.Empty) + Amount(quantity);
}

/// <summary>The Inventory value report of this branch or of one of its services (docs/SPRINT-52.md).</summary>
public sealed partial class InventoryValueViewModel(
    CommandRunner runner,
    IFileExchange files,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<InventoryValueViewModel> logger) : PageViewModel(runner)
{
    private const string CustomTitle = "Custom dates";
    private const string DayFormat = "yyyy-MM-dd";

    private static readonly (string Title, InventoryShow Show)[] ShowOptions =
    [
        ("All items", InventoryShow.All), ("With changes", InventoryShow.Moved), ("Counted", InventoryShow.Counted), ("Out of stock", InventoryShow.Out),
        ("No cost", InventoryShow.NoCost),
    ];

    private InventoryValueView? _view;
    private bool _ready;

    public IReadOnlyList<string> Periods { get; } = [.. DashboardViewModel.PeriodOptions.Select(p => p.Title), CustomTitle];

    public IReadOnlyList<string> Shows { get; } = [.. ShowOptions.Select(s => s.Title)];

    /// <summary>The service the report was opened for; null is the whole branch.</summary>
    public BusinessArea? Area { get; set; }

    public string Heading => AreaQuery.Heading(Area, "Inventory value");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom))]
    public partial string SelectedPeriod { get; set; } = "This month";

    public bool IsCustom => SelectedPeriod == CustomTitle;

    [ObservableProperty]
    public partial string FromDate { get; set; } = DateTime.Today.ToString(DayFormat, CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial string ToDate { get; set; } = DateTime.Today.ToString(DayFormat, CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial string SelectedShow { get; set; } = ShowOptions[0].Title;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>The rows on screen; a new list for every change, so a long one is drawn once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    public partial IReadOnlyList<InventoryValueRowView> Rows { get; set; } = [];

    public bool HasRows => Rows.Count > 0;

    [ObservableProperty]
    public partial string TotalTitle { get; set; } = "Stock value";

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    /// <summary>"6 in stock · 1 out of stock · 1 without a cost".</summary>
    [ObservableProperty]
    public partial string StockText { get; set; } = string.Empty;

    /// <summary>"3 items counted · difference -₱145.00"; blank when nothing was counted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCountText))]
    public partial string CountText { get; set; } = string.Empty;

    public bool HasCountText => CountText.Length > 0;

    [ObservableProperty]
    public partial bool ShowsCost { get; set; }

    /// <summary>The report is there, so its totals can be shown.</summary>
    [ObservableProperty]
    public partial bool IsLoaded { get; set; }

    [ObservableProperty]
    public partial string EmptyText { get; set; } = string.Empty;

    public static string Peso(decimal amount) => (amount < 0 ? "-" : string.Empty) + Numbers.Money(Math.Abs(amount));

    public Task LoadAsync()
    {
        _ready = true;
        return ReloadAsync();
    }

    partial void OnSelectedPeriodChanged(string value) => Reload();

    partial void OnFromDateChanged(string value) => Reload();

    partial void OnToDateChanged(string value) => Reload();

    partial void OnSelectedShowChanged(string value) => Filter();

    partial void OnSearchTextChanged(string value) => Filter();

    private void Reload()
    {
        if (_ready)
        {
            _ = ReloadAsync();
        }
    }

    private async Task ReloadAsync()
    {
        if (IsBusy)
        {
            return; // the run that is on looks again when it is done
        }

        (string, string, string) asked;
        do
        {
            asked = (SelectedPeriod, FromDate, ToDate);
            if (await PeriodAsync() is not { } days)
            {
                return;
            }

            var view = await RunAsync((sp, approvalId) => sp.GetRequiredService<ReportsHandler>().InventoryValueAsync(days.From, days.To, Area, approvalId));
            if (view is null)
            {
                return;
            }

            Show(view);
        }
        while (asked != (SelectedPeriod, FromDate, ToDate));
    }

    internal void Show(InventoryValueView view)
    {
        _view = view;
        ShowsCost = view.ShowsCost;
        var r = view.Report;
        var dates = view.From == view.To ? $"{view.To:MMM d, yyyy}" : $"{view.From:MMM d} to {view.To:MMM d, yyyy}";
        TotalTitle = (view.ShowsCost ? "Stock value · " : "Items in stock · ") + dates;
        TotalText = view.ShowsCost ? Peso(r.Value) : r.InStock.ToString("N0", CultureInfo.CurrentCulture);
        StockText = $"{r.InStock:N0} in stock · {r.Out:N0} out of stock" + (view.ShowsCost && r.NoCost > 0 ? $" · {r.NoCost:N0} without a cost" : string.Empty);
        CountText = r.Counted == 0 ? string.Empty
            : $"{r.Counted:N0} {(r.Counted == 1 ? "item" : "items")} counted" + (view.ShowsCost ? $" · difference {Peso(r.VarianceValue)}" : string.Empty);
        IsLoaded = true;
        Filter();
    }

    private void Filter()
    {
        if (_view is not { } view)
        {
            return;
        }

        var rows = view.Report.Only(ShowOptions.FirstOrDefault(s => s.Title == SelectedShow).Show).Select(r => new InventoryValueRowView(r, view.ShowsCost));
        Rows = [.. SearchText.Trim() is { Length: > 0 } words ? rows.Where(r => r.Matches(words)) : rows];
        EmptyText = view.Report.Rows.Count == 0 ? "No stock items yet." : "No item matches.";
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (await PeriodAsync() is not { } days)
        {
            return;
        }

        var file = await RunAsync((sp, approvalId) => sp.GetRequiredService<ReportsHandler>().ExportAsync(ReportKind.InventoryValue, days.From, days.To, approvalId, area: Area));
        if (file is not null && await RunAsync((_, _) => files.SaveTextFileAsync(file.FileName, file.Content)) is { } saved)
        {
            InfoMessage = $"Saved {file.Count} rows to {saved}.";
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (await PeriodAsync() is not { } days)
        {
            return;
        }

        var table = await RunAsync((sp, approvalId) => sp.GetRequiredService<ReportsHandler>().RunAsync(ReportKind.InventoryValue, days.From, days.To, approvalId, area: Area));
        if (table is not null)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, ReportsHandler.ToReceipt(table, printerSettings.Get().PaperWidth), openDrawer: false);
        }
    }

    private async Task<(DateOnly From, DateOnly To)?> PeriodAsync()
    {
        if (!IsCustom)
        {
            var period = DashboardViewModel.PeriodOptions.First(p => p.Title == SelectedPeriod).Period;
            var (from, to) = await RunAsync((sp, _) => sp.GetRequiredService<ReportsHandler>().ResolveAsync(period));
            return from == default ? null : (from, to);
        }

        static bool Read(string text, out DateOnly day) => DateOnly.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
        if (!Read(FromDate, out var first) || !Read(ToDate, out var last) || first > last)
        {
            ErrorMessage = "The first day must be before the last one.";
            return null;
        }

        return (first, last);
    }
}
