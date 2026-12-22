using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Sync;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

public sealed record ReservationStepRow(Guid Id, string Title, string Detail, bool HasSlip);

/// <summary>One reservation or pre-order (docs/SPRINT-14.md §4): deposits, a new date, money back, and pick-up at the till.</summary>
public sealed partial class ReservationViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    SyncCenter sync,
    ILogger<ReservationViewModel> logger) : AgreedLinesViewModel(runner, navigator)
{
    private readonly List<PaymentMethodSetting> _methods = [];
    private Guid? _id;
    private Guid? _quotationId;
    private decimal _balance;

    // The units can be set aside now, except on a pre-order: nothing is here yet.
    protected override bool TakesSerials => !IsPreOrder;

    [ObservableProperty]
    public partial string Heading { get; set; } = "New reservation";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpened), nameof(ShowDeposit), nameof(DepositButton))]
    public partial bool IsNew { get; set; } = true;

    public bool IsOpened => !IsNew;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DateText))]
    public partial bool IsPreOrder { get; set; }

    public string DateText => IsPreOrder ? "Expected on" : "Pick up by";

    [ObservableProperty]
    public partial string Date { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    // ---- Kept ----------------------------------------------------------------------------------------------------------

    public ObservableCollection<ListRow> Items { get; } = [];

    public ObservableCollection<ReservationStepRow> Steps { get; } = [];

    /// <summary>Still open: can be picked up, moved or cancelled.</summary>
    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlert))]
    public partial string? Alert { get; set; }

    public bool HasAlert => Alert is not null;

    [ObservableProperty]
    public partial string Details { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PickUpText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Rule { get; set; } = string.Empty;

    // ---- Money ---------------------------------------------------------------------------------------------------------

    public ObservableCollection<string> MethodNames { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDeposit))]
    public partial bool AddsDeposit { get; set; }

    public bool ShowDeposit => IsNew || AddsDeposit;

    public string DepositButton => IsNew ? "Take the deposit and reserve" : "Take the deposit";

    [ObservableProperty]
    public partial bool ShowGiveBack { get; set; }

    [ObservableProperty]
    public partial string Amount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Tendered { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Reference { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Reason { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CancelsIt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCash), nameof(IsNotCash))]
    public partial string? SelectedMethod { get; set; }

    private PaymentMethodSetting? Method => _methods.FirstOrDefault(m => m.Name == SelectedMethod);

    public bool IsCash => Method?.IsCash == true;

    public bool IsNotCash => Method is { IsCash: false };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    public async Task LoadAsync(Guid? id, Guid? quotationId, bool preOrder)
    {
        _methods.AddRange(await RunAsync((sp, _) => sp.GetRequiredService<ReservationHandler>().ListMethodsAsync()) ?? []);
        foreach (var m in _methods)
        {
            MethodNames.Add(m.Name);
        }

        SelectedMethod = _methods.FirstOrDefault(m => m.IsCash)?.Name ?? MethodNames.FirstOrDefault();
        if (id is { } existing)
        {
            _id = existing;
            await ShowAsync();
            return;
        }

        IsPreOrder = preOrder;
        Heading = preOrder ? "New pre-order" : "New reservation";
        if (quotationId is { } qid && await RunAsync((sp, _) => sp.GetRequiredService<QuotationHandler>().GetAsync(qid)) is { } q)
        {
            // A package stays open for the next customer; its prices are today's.
            _quotationId = q.Row.IsPackage ? null : qid;
            ShowCustomer(q.CustomerId, q.Row.CustomerName, q.Phone);
            Notes = q.Row.Title;
            await ShowLinesAsync(q.Lines, keepPrices: q.PricesHold && !q.Row.IsPackage);
        }
    }

    public Task ReturnAsync() => _id is null ? Task.CompletedTask : ShowAsync();

    private async Task ShowAsync()
    {
        if (_id is not { } id || await RunAsync((sp, _) => sp.GetRequiredService<ReservationHandler>().GetAsync(id)) is not { } v)
        {
            return;
        }

        var r = v.Row;
        var culture = CultureInfo.CurrentCulture;
        IsNew = false;
        AddsDeposit = false;
        ShowGiveBack = false;
        IsPreOrder = r.IsPreOrder;
        IsActive = r.Status == ReservationStatus.Open;
        _balance = r.Balance;
        Heading = $"{(r.IsPreOrder ? "Pre-order" : "Reservation")} {r.Number}";
        StatusText = r.Status switch
        {
            ReservationStatus.PickedUp => $"Picked up{(v.SaleNumber is null ? string.Empty : $" with {v.SaleNumber}")}",
            ReservationStatus.Cancelled => v.Kept > 0 ? $"Cancelled · the store kept {Numbers.Money(v.Kept)}" : "Cancelled",
            _ => $"Deposit {Numbers.Money(r.Balance)} · to pay {Numbers.Money(r.ToPay)}",
        };
        Alert = r.Overdue ? "Past its day. Call the customer, move the date, or cancel it." : null;
        Details = string.Join("\n", new[]
        {
            r.CustomerName + (r.Phone is null ? string.Empty : $" · {r.Phone}"),
            $"{DateText} {r.Date.ToString("MMM d, yyyy", culture)}",
            $"Total {Numbers.Money(r.Total)}",
            v.Notes,
        }.Where(x => !string.IsNullOrEmpty(x)));
        PickUpText = $"Pick up: pay {Numbers.Money(r.ToPay)} at the till";
        Rule = v.Rule ?? string.Empty;
        Items.Clear();
        foreach (var l in v.Lines)
        {
            Items.Add(new ListRow(Guid.Empty, l.Name, $"{Numbers.Quantity(l.Quantity)} {l.UnitCode} × {Numbers.Money(l.Price)}"
                + (l.Serials is { Count: > 0 } s ? " · SN " + string.Join(", ", s.Select(x => SerialItem.From(x).Display)) : string.Empty)));
        }

        Steps.Clear();
        foreach (var s in v.Steps)
        {
            Steps.Add(new ReservationStepRow(s.Id, s.Amount == 0 ? s.What : $"{s.What} {Numbers.Money(s.Amount)}", string.Join(" · ",
                new[] { s.LocalTime.ToString("MMM d, h:mm tt", culture), s.Detail, s.UserName }.Where(x => !string.IsNullOrEmpty(x))), s.HasSlip));
        }
    }

    [RelayCommand]
    private void StartDeposit()
    {
        Clear();
        ShowGiveBack = false;
        AddsDeposit = !AddsDeposit;
    }

    [RelayCommand]
    private void StartGiveBack()
    {
        Clear();
        AddsDeposit = false;
        Amount = Numbers.Money(_balance);
        CancelsIt = true;
        ShowGiveBack = !ShowGiveBack;
    }

    private void Clear() => Amount = Tendered = Reference = Reason = string.Empty;

    [RelayCommand]
    private async Task TakeDepositAsync()
    {
        if (Method is not { } method)
        {
            ErrorMessage = "Choose how the deposit is paid.";
            return;
        }

        if (!Numbers.TryParse(Amount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Type the deposit.";
            return;
        }

        var tendered = amount;
        if (method.IsCash && !string.IsNullOrWhiteSpace(Tendered) && (!Numbers.TryParse(Tendered, out tendered) || tendered < amount))
        {
            ErrorMessage = "The cash received is less than the deposit.";
            return;
        }

        var deposit = new DepositInput(amount, method.Code, tendered, method.IsCash ? null : Reference);
        DepositResult? result;
        if (_id is { } id)
        {
            result = await RunAsync((sp, approvalId) => sp.GetRequiredService<ReservationHandler>().AddDepositAsync(new AddDepositCommand(id, deposit, approvalId)));
        }
        else
        {
            if (ReadLines() is not { } lines)
            {
                return;
            }

            var command = new CreateReservationCommand(IsPreOrder, CustomerId, CustomerName, Phone, lines, Day(Date), Notes, deposit, _quotationId);
            result = await RunAsync((sp, approvalId) => sp.GetRequiredService<ReservationHandler>().CreateAsync(command with { ApprovalId = approvalId }));
        }

        await DoneAsync(result, tendered, result is { Change: > 0 } ? $"Change {Numbers.Money(result.Change)}." : "Deposit taken.");
    }

    [RelayCommand]
    private async Task GiveBackAsync()
    {
        decimal amount = 0;
        if (_id is not { } id || Method is not { } method || (!string.IsNullOrWhiteSpace(Amount) && !Numbers.TryParse(Amount, out amount)))
        {
            ErrorMessage = "Type the amount given back.";
            return;
        }

        var kept = _balance - amount;
        if (CancelsIt && !await Navigator.ConfirmAsync("Cancel the reservation",
                $"Give back {Numbers.Money(amount)}" + (kept > 0 ? $" and keep {Numbers.Money(kept)}" : string.Empty) + "? The items are free to sell again.",
                "Cancel it", "Go back"))
        {
            return;
        }

        var command = new GiveBackCommand(id, amount, method.Code, Reason, CancelsIt, method.IsCash ? null : Reference);
        await DoneAsync(await RunAsync((sp, approvalId) => sp.GetRequiredService<ReservationHandler>().GiveBackAsync(command with { ApprovalId = approvalId })), 0,
            CancelsIt ? "Cancelled." : "Recorded.");
    }

    private async Task DoneAsync(DepositResult? result, decimal tendered, string message)
    {
        if (result is null)
        {
            return;
        }

        _id = result.ReservationId;
        Clear();
        sync.Kick();
        await ShowAsync();
        Notify.Show(NoticeKind.Success, message);
        if (result.SlipNumber is not null)
        {
            await PrintAsync(result.EntryId, tendered, reprint: false, result.OpenDrawer);
        }
    }

    [RelayCommand]
    private Task ReprintAsync(ReservationStepRow row) => PrintAsync(row.Id, 0, reprint: true, openDrawer: false);

    private async Task PrintAsync(Guid entryId, decimal tendered, bool reprint, bool openDrawer)
    {
        var width = printerSettings.Get().PaperWidth;
        if (_id is { } id
            && await RunAsync((sp, _) => sp.GetRequiredService<ReservationHandler>().SlipAsync(id, entryId, width, tendered, reprint)) is { } slip)
        {
            SlipText = DocumentOutput.Text(slip);
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer);
        }
    }

    [RelayCommand]
    private async Task MoveDateAsync()
    {
        var typed = await Navigator.PromptAsync("New date", "Type the new day, e.g. 2027-01-15.", "Save", 10);
        if (_id is not { } id || string.IsNullOrWhiteSpace(typed))
        {
            return;
        }

        if (Day(typed.Trim()) is not { } day)
        {
            ErrorMessage = "Type the date as year-month-day, e.g. 2027-01-15.";
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ReservationHandler>().MoveDateAsync(id, day, null, approvalId)))
        {
            sync.Kick();
            await ShowAsync();
            Notify.Show(NoticeKind.Success, "The date is moved.");
        }
    }

    /// <summary>Opens Sell with the reserved items; the deposit is taken off there.</summary>
    [RelayCommand]
    private Task PickUpAsync() => _id is { } id
        ? Navigator.GoToAsync(Routes.Till, new Dictionary<string, object> { [Routes.ReservationParameter] = id })
        : Task.CompletedTask;
}
