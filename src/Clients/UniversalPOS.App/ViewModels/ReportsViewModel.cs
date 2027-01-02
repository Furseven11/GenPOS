using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>One row of a report: the first cell as the title, the other cells as "column: value".</summary>
public sealed record ReportRowView(string Title, string Detail, bool IsTotal);

/// <summary>
/// Reports (sales, profit, stock, cash, customers, suppliers, expenses) or, in BIR mode, the BIR backend reports and the
/// monthly sales export: pick, run for a period, read, export CSV, print a summary.
/// </summary>
public sealed partial class ReportsViewModel(
    CommandRunner runner,
    INavigator navigator,
    IFileExchange files,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<ReportsViewModel> logger) : PageViewModel(runner)
{
    public const string BirMode = "bir";

    private const string MonthlyTitle = "Monthly sales export (per terminal, from Z-readings)";
    private const string CustomTitle = "Custom dates";

    private readonly List<(string Title, ReportKind? Kind, BirReportKind? Bir, bool UsesPeriod)> _options = [];
    private ReportTable? _table;

    public ObservableCollection<string> ReportTitles { get; } = [];

    public IReadOnlyList<string> Periods { get; } = [.. DashboardViewModel.PeriodOptions.Select(p => p.Title), CustomTitle];

    public ObservableCollection<ReportRowView> Rows { get; } = [];

    /// <summary>The business the reports were opened for; null is the whole store.</summary>
    public BusinessArea? Area { get; private set; }

    [ObservableProperty]
    public partial bool IsBir { get; set; }

    [ObservableProperty]
    public partial string Heading { get; set; } = "Reports";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPeriod), nameof(IsMonthly))]
    public partial string? SelectedReport { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom))]
    public partial string SelectedPeriod { get; set; } = "Today";

    public bool IsCustom => SelectedPeriod == CustomTitle && ShowPeriod;

    public bool IsMonthly => SelectedReport == MonthlyTitle;

    public bool ShowPeriod => _options.FirstOrDefault(o => o.Title == SelectedReport).UsesPeriod;

    [ObservableProperty]
    public partial string FromDate { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ToDate { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Month { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TableTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Note { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable))]
    public partial bool TableShown { get; set; }

    public bool HasTable => TableShown;

    partial void OnSelectedReportChanged(string? value) => OnPropertyChanged(nameof(IsCustom));

    /// <summary>The menu's top bar already names the service.</summary>
    [ObservableProperty]
    public partial bool ShowHeading { get; set; } = true;

    /// <summary>Inventory value and the Delivery report have screens of their own (docs/SPRINT-52.md, docs/SPRINT-54.md). E-wallet &amp; bills has no stock.</summary>
    [ObservableProperty]
    public partial bool ShowInventory { get; set; }

    [RelayCommand]
    private Task OpenInventoryAsync() => navigator.GoToAsync(Routes.InventoryValue, AreaQuery.With(Area));

    [RelayCommand]
    private Task OpenDeliveriesAsync() => navigator.GoToAsync(Routes.DeliveryReport, AreaQuery.With(Area));

    /// <param name="ofService">Opened as the Reports tool of a service; without <paramref name="area"/> that is E-wallet &amp; bills.</param>
    public async Task LoadAsync(bool bir, BusinessArea? area = null, bool ofService = false)
    {
        ShowHeading = !ofService;
        ShowInventory = !bir && (area is not null || !ofService);
        IsBir = bir;
        Area = area;
        Heading = bir ? "BIR backend reports" : area is { } a ? $"{BusinessAreas.Title(a)} reports" : "Reports";
        _options.Clear();
        if (bir)
        {
            _options.AddRange(BirReportsHandler.Options.Select(o => (o.Title, (ReportKind?)null, (BirReportKind?)o.Kind, true)));
            _options.Add((MonthlyTitle, null, null, false));
        }
        else if (area is { } only)
        {
            var profit = await RunAsync((sp, _) => sp.GetRequiredService<ReportsHandler>().CanSeeProfitAsync());
            _options.AddRange(ReportsHandler.OptionsFor(only).Where(o => profit || !o.NeedsProfit)
                .Select(o => ($"{o.Group}: {o.Title}", (ReportKind?)o.Kind, (BirReportKind?)null, o.UsesPeriod)));
        }
        else if (ofService)
        {
            _options.AddRange(ReportsHandler.EServiceOptions.Select(o => (o.Title, (ReportKind?)o.Kind, (BirReportKind?)null, o.UsesPeriod)));
        }
        else
        {
            var profit = await RunAsync((sp, _) => sp.GetRequiredService<ReportsHandler>().CanSeeProfitAsync());
            var food = (await RunAsync((sp, _) => sp.GetRequiredService<UniversalPOS.Application.Food.FoodHandler>().GetSettingsAsync()))?.Enabled == true;
            var gadgets = AppChrome.Current?.Modules.Gadgets == true;
            _options.AddRange(ReportsHandler.Options.Where(o => (profit || !o.NeedsProfit) && (food || o.Group != ReportsHandler.FoodGroup)
                    && (gadgets || o.Group != ReportsHandler.GadgetGroup))
                .Select(o => ($"{o.Group}: {o.Title}", (ReportKind?)o.Kind, (BirReportKind?)null, o.UsesPeriod)));
        }

        _options.RemoveAll(o => o.Kind == ReportKind.InventoryValue);
        ReportTitles.Clear();
        foreach (var o in _options)
        {
            ReportTitles.Add(o.Title);
        }

        SelectedReport = ReportTitles.FirstOrDefault();
        var today = DateTime.Today;
        FromDate = ToDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Month = today.AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private async Task RunReportAsync()
    {
        var table = await LoadTableAsync();
        if (table is null)
        {
            return;
        }

        _table = table;
        TableTitle = table.From == table.To ? $"{table.Title} · {table.From:MMM d, yyyy}" : $"{table.Title} · {table.From:MMM d} to {table.To:MMM d, yyyy}";
        Note = table.Note;
        Rows.Clear();
        foreach (var row in table.Rows.Take(500))
        {
            Rows.Add(View(table, row, false));
        }

        if (table.Totals is { } totals)
        {
            Rows.Add(View(table, totals, true));
        }

        InfoMessage = table.Rows.Count == 0 ? "Nothing in this period." : table.Rows.Count > 500 ? $"Showing 500 of {table.Rows.Count} rows; export CSV for all." : null;
        TableShown = true;
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        var option = _options.FirstOrDefault(o => o.Title == SelectedReport);
        ExportFile? file;
        if (IsMonthly)
        {
            if (!TryMonth(out var y, out var m))
            {
                return;
            }

            file = await RunAsync((sp, approvalId) => sp.GetRequiredService<BirReportsHandler>().MonthlyExportAsync(y, m, approvalId));
        }
        else
        {
            if (await PeriodAsync() is not { } period)
            {
                return;
            }

            file = option.Bir is { } bir
                ? await RunAsync((sp, approvalId) => sp.GetRequiredService<BirReportsHandler>().ExportAsync(bir, period.From, period.To, approvalId))
                : await RunAsync((sp, approvalId) => sp.GetRequiredService<ReportsHandler>().ExportAsync(option.Kind!.Value, period.From, period.To, approvalId, area: Area));
        }

        if (file is null)
        {
            return;
        }

        var saved = await RunAsync((_, _) => files.SaveTextFileAsync(file.FileName, file.Content));
        if (saved is not null)
        {
            InfoMessage = $"Saved {file.Count} rows to {saved}.";
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (_table is null)
        {
            await RunReportAsync();
        }

        if (_table is { } table)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, ReportsHandler.ToReceipt(table, printerSettings.Get().PaperWidth), openDrawer: false);
        }
    }

    private async Task<ReportTable?> LoadTableAsync()
    {
        var option = _options.FirstOrDefault(o => o.Title == SelectedReport);
        if (option.Title is null)
        {
            ErrorMessage = "Choose a report.";
            return null;
        }

        if (IsMonthly)
        {
            return TryMonth(out var y, out var m)
                ? await RunAsync((sp, approvalId) => sp.GetRequiredService<BirReportsHandler>().MonthlyAsync(y, m, approvalId))
                : null;
        }

        if (await PeriodAsync() is not { } period)
        {
            return null;
        }

        return option.Bir is { } bir
            ? await RunAsync((sp, approvalId) => sp.GetRequiredService<BirReportsHandler>().RunAsync(bir, period.From, period.To, approvalId))
            : await RunAsync((sp, approvalId) => sp.GetRequiredService<ReportsHandler>().RunAsync(option.Kind!.Value, period.From, period.To, approvalId, area: Area));
    }

    private async Task<(DateOnly From, DateOnly To)?> PeriodAsync()
    {
        if (IsCustom)
        {
            if (!DateOnly.TryParseExact(FromDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)
                || !DateOnly.TryParseExact(ToDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                ErrorMessage = "Pick both dates from the calendar.";
                return null;
            }

            return (f, t);
        }

        var period = DashboardViewModel.PeriodOptions.FirstOrDefault(p => p.Title == SelectedPeriod).Period;
        var (from, to) = await RunAsync((sp, _) => sp.GetRequiredService<ReportsHandler>().ResolveAsync(period == 0 ? ReportPeriod.Today : period));
        return from == default ? null : (from, to);
    }

    private bool TryMonth(out int year, out int month)
    {
        year = month = 0;
        if (DateTime.TryParseExact(Month.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            (year, month) = (d.Year, d.Month);
            return true;
        }

        ErrorMessage = "Pick the month from the calendar.";
        return false;
    }

    private static ReportRowView View(ReportTable table, IReadOnlyList<string> row, bool total)
    {
        var parts = new List<string>();
        for (var i = 1; i < row.Count && i < table.Columns.Count; i++)
        {
            if (!string.IsNullOrEmpty(row[i]))
            {
                parts.Add($"{table.Columns[i]}: {row[i]}");
            }
        }

        return new ReportRowView(row.Count > 0 ? row[0] : string.Empty, string.Join(" · ", parts), total);
    }
}
