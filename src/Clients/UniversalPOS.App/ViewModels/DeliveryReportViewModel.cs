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

/// <summary>One delivery of the report, ready to show.</summary>
public sealed class DeliveryRowView(DeliveryRow row, bool showsCost, IRelayCommand<DeliveryRow> open)
{
    public DeliveryRow Row => row;

    public IRelayCommand<DeliveryRow> OpenCommand => open;

    public string Supplier => row.Supplier ?? "No supplier";

    public string Reference => row.Reference ?? "No receipt number";

    public string Day => row.ReceivedAt.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    public string Number => row.Number;

    public string DayAndNumber => $"{Day} · {row.Number}";

    public string Items => row.Lines.Count.ToString("N0", CultureInfo.CurrentCulture);

    public bool ShowsCost => showsCost;

    public DeliveryPaid? Paid => showsCost ? row.Paid : null;

    public string Total => Numbers.Money(row.Total);

    public bool IsOwed => row.StillToPay > 0;

    public string StillToPay => IsOwed ? Numbers.Money(row.StillToPay) : "—";

    public string Due => IsOwed && row.DueOn is { } day ? "due " + day.ToString("MMM d", CultureInfo.InvariantCulture) : string.Empty;

    public bool HasDue => Due.Length > 0;
}

/// <summary>What this branch received from suppliers, or one of its services (docs/SPRINT-54.md): from every counter and the owner portal.</summary>
public sealed partial class DeliveryReportViewModel(
    CommandRunner runner,
    INavigator navigator,
    IFileExchange files,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<DeliveryReportViewModel> logger) : PageViewModel(runner)
{
    private const string CustomTitle = "Custom dates";
    private const string LastMonth = "Last month";
    private const string AllSuppliers = "All suppliers";
    private const string DayFormat = "yyyy-MM-dd";

    private static readonly (string Title, DeliveryShow Show)[] ShowOptions =
        [("Paid and not paid", DeliveryShow.All), ("Paid", DeliveryShow.Paid), ("Still to pay", DeliveryShow.ToPay)];

    private DeliveryReportView? _view;
    private bool _ready;

    public IReadOnlyList<string> Periods { get; } = [.. DashboardViewModel.PeriodOptions.Select(p => p.Title), LastMonth, CustomTitle];

    public IReadOnlyList<string> Shows { get; } = [.. ShowOptions.Select(s => s.Title)];

    /// <summary>The service the report was opened for; null is the whole branch.</summary>
    public BusinessArea? Area { get; set; }

    public string Heading => AreaQuery.Heading(Area, "Delivery report");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom))]
    public partial string SelectedPeriod { get; set; } = "This month";

    public bool IsCustom => SelectedPeriod == CustomTitle;

    [ObservableProperty]
    public partial string FromDate { get; set; } = DateTime.Today.ToString(DayFormat, CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial string ToDate { get; set; } = DateTime.Today.ToString(DayFormat, CultureInfo.InvariantCulture);

    /// <summary>Of the deliveries in these dates.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Suppliers { get; set; } = [AllSuppliers];

    /// <summary>Null for a moment when the list changes: the box lets go of its choice then.</summary>
    [ObservableProperty]
    public partial string? SelectedSupplier { get; set; } = AllSuppliers;

    [ObservableProperty]
    public partial string SelectedShow { get; set; } = ShowOptions[0].Title;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>The rows on screen; a new list for every change, so a long one is drawn once.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<DeliveryRowView> Rows { get; set; } = [];

    [ObservableProperty]
    public partial string TotalTitle { get; set; } = "Total cost";

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    /// <summary>"6 deliveries · 3 paid in full".</summary>
    [ObservableProperty]
    public partial string CountText { get; set; } = string.Empty;

    /// <summary>"Still to pay ₱12,300.00 · 3 deliveries"; blank when nothing is owed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwedText))]
    public partial string OwedText { get; set; } = string.Empty;

    public bool HasOwedText => OwedText.Length > 0;

    [ObservableProperty]
    public partial bool ShowsCost { get; set; }

    [ObservableProperty]
    public partial bool IsLoaded { get; set; }

    [ObservableProperty]
    public partial string EmptyText { get; set; } = string.Empty;

    public Task LoadAsync()
    {
        _ready = true;
        return ReloadAsync();
    }

    partial void OnSelectedPeriodChanged(string value) => Reload();

    partial void OnFromDateChanged(string value) => Reload();

    partial void OnToDateChanged(string value) => Reload();

    partial void OnSelectedSupplierChanged(string? value) => Filter();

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

            var view = await RunAsync((sp, approvalId) => sp.GetRequiredService<DeliveryReportHandler>().ViewAsync(days.From, days.To, Area, approvalId));
            if (view is null)
            {
                return;
            }

            Show(view);
        }
        while (asked != (SelectedPeriod, FromDate, ToDate));
    }

    internal void Show(DeliveryReportView view)
    {
        _view = null; // the boxes below change first
        ShowsCost = view.ShowsCost;
        var names = view.Report.SupplierNames;
        var chosen = names.FirstOrDefault(n => string.Equals(n, SelectedSupplier, StringComparison.CurrentCultureIgnoreCase)) ?? AllSuppliers;
        if (!Suppliers.Skip(1).SequenceEqual(names))
        {
            Suppliers = [AllSuppliers, .. names];
        }

        SelectedSupplier = chosen;
        _view = view;
        IsLoaded = true;
        Filter();
    }

    private DeliveryFilter Chosen => new(SelectedSupplier is null or AllSuppliers ? null : SelectedSupplier, ShowOptions.FirstOrDefault(s => s.Title == SelectedShow).Show, SearchText);

    private void Filter()
    {
        if (_view is not { } view)
        {
            return;
        }

        var r = view.Report.Only(Chosen);
        Rows = [.. r.Rows.Select(d => new DeliveryRowView(d, view.ShowsCost, OpenDeliveryCommand))];
        EmptyText = view.Report.Rows.Count == 0 ? "No deliveries in these dates." : "No delivery matches.";
        var dates = view.From == view.To ? $"{view.To:MMM d, yyyy}" : $"{view.From:MMM d} to {view.To:MMM d, yyyy}";
        TotalTitle = (view.ShowsCost ? "Total cost · " : "Deliveries · ") + dates;
        TotalText = view.ShowsCost ? Numbers.Money(r.Total) : r.Rows.Count.ToString("N0", CultureInfo.CurrentCulture);
        CountText = view.ShowsCost ? $"{Deliveries(r.Rows.Count)} · {r.PaidInFull:N0} paid in full" : $"from {r.Suppliers:N0} {(r.Suppliers == 1 ? "supplier" : "suppliers")}";
        OwedText = r.ToPay == 0 ? string.Empty : $"Still to pay {Numbers.Money(r.StillToPay)} · {Deliveries(r.ToPay)}";
    }

    private static string Deliveries(int count) => $"{count:N0} {(count == 1 ? "delivery" : "deliveries")}";

    [RelayCommand]
    private Task OpenDeliveryAsync(DeliveryRow? row) => row is null ? Task.CompletedTask
        : navigator.GoToAsync(Routes.Delivery, AreaQuery.With(Area, (Routes.DeliveryParameter, new DeliveryPageData(row, ShowsCost))));

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (await PeriodAsync() is not { } days)
        {
            return;
        }

        var file = await RunAsync((sp, approvalId) => sp.GetRequiredService<DeliveryReportHandler>().ExportAsync(days.From, days.To, Chosen, Area, approvalId));
        if (file is not null && await RunAsync((_, _) => files.SaveTextFileAsync(file.FileName, file.Content)) is { } saved)
        {
            InfoMessage = $"Saved {file.Count} rows to {saved}.";
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (_view is { } view)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger,
                DeliveryReportHandler.ToReceipt(view, view.Report.Only(Chosen), Heading, printerSettings.Get().PaperWidth), openDrawer: false);
        }
    }

    private async Task<(DateOnly From, DateOnly To)?> PeriodAsync()
    {
        if (!IsCustom)
        {
            var monthBefore = SelectedPeriod == LastMonth;
            var period = monthBefore ? ReportPeriod.ThisMonth : DashboardViewModel.PeriodOptions.First(p => p.Title == SelectedPeriod).Period;
            var (from, to) = await RunAsync((sp, _) => sp.GetRequiredService<ReportsHandler>().ResolveAsync(period));
            return from == default ? null : monthBefore ? (from.AddMonths(-1), from.AddDays(-1)) : (from, to);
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

/// <summary>What the report hands over to the screen of one delivery.</summary>
public sealed record DeliveryPageData(DeliveryRow Delivery, bool ShowsCost);

public sealed record DeliveryItemView(string Name, string Total, string Detail, string Expires, bool ShowsLine)
{
    public bool HasExpires => Expires.Length > 0;
}

/// <summary>One delivery of the report with its items.</summary>
public sealed partial class DeliveryViewModel(
    CommandRunner runner,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<DeliveryViewModel> logger) : PageViewModel(runner)
{
    private DeliveryPageData? _data;

    [ObservableProperty]
    public partial string Supplier { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WhenText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WhereText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DeliveryPaid? Paid { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DeliveryItemView> Items { get; set; } = [];

    [ObservableProperty]
    public partial bool ShowsCost { get; set; }

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    /// <summary>False when nobody recorded whether it was paid.</summary>
    [ObservableProperty]
    public partial bool KnowsPaid { get; set; }

    [ObservableProperty]
    public partial string PaidText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OwedTitle { get; set; } = "Still to pay";

    [ObservableProperty]
    public partial string OwedText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    public partial string Notes { get; set; } = string.Empty;

    public bool HasNotes => Notes.Length > 0;

    public void Show(DeliveryPageData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
        var d = data.Delivery;
        Supplier = d.Supplier ?? "No supplier";
        WhenText = $"{d.ReceivedAt.ToString("MMM d, yyyy, h:mm tt", CultureInfo.InvariantCulture)} · {d.Number}";
        WhereText = (d.Reference is { } reference ? $"Their receipt {reference} · received on " : "Received on ") + d.Place;
        ShowsCost = data.ShowsCost;
        Paid = data.ShowsCost ? d.Paid : null;
        Items = [.. d.Lines.Select((l, i) =>
        {
            var quantity = $"{l.Quantity.ToString("#,0.####", CultureInfo.CurrentCulture)} {l.Unit}".TrimEnd();
            return new DeliveryItemView(l.Name, data.ShowsCost ? Numbers.Money(l.Total) : string.Empty, data.ShowsCost ? $"{quantity} at {Numbers.Money(l.UnitCost)}" : quantity,
                l.ExpiresOn is { } day ? "Expires " + day.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) : string.Empty, i > 0);
        })];
        TotalText = Numbers.Money(d.Total);
        KnowsPaid = d.Owed is not null;
        PaidText = Numbers.Money(d.Total - d.StillToPay);
        OwedTitle = d.StillToPay > 0 && d.DueOn is { } due ? "Still to pay, due " + due.ToString("MMM d", CultureInfo.InvariantCulture) : "Still to pay";
        OwedText = Numbers.Money(d.StillToPay);
        Notes = d.Notes ?? string.Empty;
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (_data is { } data)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, DeliveryReportHandler.ToReceipt(data.Delivery, data.ShowsCost, printerSettings.Get().PaperWidth), openDrawer: false);
        }
    }
}
