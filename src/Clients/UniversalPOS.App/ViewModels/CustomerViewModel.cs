using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

public sealed record LedgerLineRow(LedgerRow Line)
{
    public string Title => $"{Line.Description} · {(Line.Amount > 0 ? "+" : "−")}{Numbers.Money(Math.Abs(Line.Amount))}";

    public string Detail => $"{Line.OccurredAt:MMM d, yyyy h:mm tt}" + (Line.Reference is null ? string.Empty : $" · {Line.Reference}")
                            + $" · balance {(Line.BalanceAfter < 0 ? $"advance {Numbers.Money(-Line.BalanceAfter)}" : Numbers.Money(Line.BalanceAfter))}";

    public bool CanVoid => Line.CanVoid;
}

public enum CustomerPanel
{
    Ledger = 0,
    Payment = 1,
    Statement = 2,
}

/// <summary>One customer: balance, aging, ledger; take a payment (slip), void today's payment, adjust, statement of account.</summary>
public sealed partial class CustomerViewModel(
    CommandRunner runner,
    INavigator navigator,
    IFileExchange files,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<CustomerViewModel> logger) : PageViewModel(runner)
{
    private Guid _id;
    private ReceiptDocument? _document;
    private CustomerStatement? _statement;

    public ObservableCollection<LedgerLineRow> Lines { get; } = [];

    private readonly List<PaymentMethodSetting> _methods = [];

    public ObservableCollection<string> MethodNames { get; } = [];

    [ObservableProperty]
    public partial string? SelectedMethodName { get; set; }

    partial void OnSelectedMethodNameChanged(string? value) => SelectedMethod = _methods.FirstOrDefault(m => m.Name == value);

    public IReadOnlyList<string> Filters { get; } = ["All", "Charges only", "Payments only"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLedger), nameof(ShowPayment), nameof(ShowStatement))]
    public partial CustomerPanel Panel { get; set; }

    public bool ShowLedger => Panel == CustomerPanel.Ledger;

    public bool ShowPayment => Panel == CustomerPanel.Payment;

    public bool ShowStatement => Panel == CustomerPanel.Statement;

    [ObservableProperty]
    public partial string Heading { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BalanceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CreditText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AgingText { get; set; } = string.Empty;

    // Payment.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReference), nameof(IsCash))]
    public partial PaymentMethodSetting? SelectedMethod { get; set; }

    public bool NeedsReference => SelectedMethod?.RequiresReference == true;

    public bool IsCash => SelectedMethod?.IsCash == true;

    [ObservableProperty]
    public partial string PayAmount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PayTendered { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PayReference { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PayRemarks { get; set; } = string.Empty;

    // Statement.
    [ObservableProperty]
    public partial DateTime StatementFrom { get; set; } = DateTime.Today.AddMonths(-1);

    [ObservableProperty]
    public partial DateTime StatementTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string StatementFilterText { get; set; } = "All";

    // Slip / statement preview.
    [ObservableProperty]
    public partial string PreviewText { get; set; } = string.Empty;

    public async Task LoadAsync(Guid id)
    {
        _id = id;
        var d = await RunAsync((sp, _) => sp.GetRequiredService<CustomerHandler>().GetAsync(id));
        if (d is null)
        {
            return;
        }

        Heading = $"{d.Name} ({d.Code})" + d.Status switch
        {
            CustomerStatus.Blocked => " · BLOCKED",
            CustomerStatus.Inactive => " · inactive",
            _ => string.Empty,
        };
        Detail = string.Join(" · ", new[] { d.Phone, d.Address, d.Notes }.Where(s => !string.IsNullOrWhiteSpace(s)));
        BalanceText = d.Advance > 0 ? $"Advance {Numbers.Money(d.Advance)}" : $"Utang {Numbers.Money(d.Owed)}";
        CreditText = $"Limit {Numbers.Money(d.CreditLimit)} · can still charge {Numbers.Money(d.Available)}"
                     + (d.TermsDays is { } t ? $" · {t} days to pay" : string.Empty)
                     + (d.LastPaymentAt is { } p ? $" · last paid {p.ToLocalTime():MMM d, yyyy}" : string.Empty);
        var a = d.Aging;
        AgingText = $"Current {Numbers.Money(a.Current)} · 1–30 {Numbers.Money(a.Days1To30)} · 31–60 {Numbers.Money(a.Days31To60)}"
                    + $" · 61–90 {Numbers.Money(a.Days61To90)} · over 90 {Numbers.Money(a.Over90)}";
        Lines.Clear();
        foreach (var l in d.RecentLines)
        {
            Lines.Add(new LedgerLineRow(l));
        }
    }

    [RelayCommand]
    private void ShowLedgerPanel() => Panel = CustomerPanel.Ledger;

    [RelayCommand]
    private async Task ShowPaymentPanelAsync()
    {
        if (_methods.Count == 0)
        {
            var methods = await RunAsync((sp, _) => sp.GetRequiredService<CustomerPaymentHandler>().ListMethodsAsync());
            foreach (var m in methods ?? [])
            {
                _methods.Add(m);
                MethodNames.Add(m.Name);
            }
        }

        SelectedMethodName ??= (_methods.FirstOrDefault(m => m.IsCash) ?? _methods.FirstOrDefault())?.Name;
        PayAmount = PayTendered = PayReference = PayRemarks = string.Empty;
        PreviewText = string.Empty;
        Panel = CustomerPanel.Payment;
    }

    [RelayCommand]
    private void ShowStatementPanel()
    {
        PreviewText = string.Empty;
        Panel = CustomerPanel.Statement;
    }

    [RelayCommand]
    private Task EditAsync() => navigator.GoToAsync(Routes.CustomerEdit, new Dictionary<string, object> { [Routes.IdParameter] = _id });

    [RelayCommand]
    private async Task TakePaymentAsync()
    {
        if (!Numbers.TryParse(PayAmount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Enter the amount paid.";
            return;
        }

        decimal tendered = 0;
        if (IsCash && !string.IsNullOrWhiteSpace(PayTendered) && !Numbers.TryParse(PayTendered, out tendered))
        {
            ErrorMessage = "Enter the cash received as a number.";
            return;
        }

        if (SelectedMethod is not { } method)
        {
            ErrorMessage = "Choose how the customer pays.";
            return;
        }

        var (id, reference, remarks) = (_id, PayReference, PayRemarks);
        var width = printerSettings.Get().PaperWidth;
        var outcome = await RunAsync(async (sp, approvalId) =>
        {
            var handler = sp.GetRequiredService<CustomerPaymentHandler>();
            var result = await handler.TakePaymentAsync(new TakePaymentCommand(id, amount, method.Code, tendered, reference, remarks, approvalId));
            return (result, await handler.GetSlipAsync(result.PaymentId, width));
        });
        if (outcome.result is null)
        {
            return;
        }

        var r = outcome.result;
        await LoadAsync(id);
        Panel = CustomerPanel.Payment;
        InfoMessage = $"Payment {r.Number} saved."
                      + (r.Change > 0 ? $" Change {Numbers.Money(r.Change)}." : string.Empty)
                      + (r.BalanceAfter < 0 ? $" Advance {Numbers.Money(-r.BalanceAfter)}." : $" Balance {Numbers.Money(r.BalanceAfter)}.");
        PayAmount = PayTendered = PayReference = PayRemarks = string.Empty;
        await ShowAndPrintAsync(outcome.Item2, r.PaidWithCash);
    }

    [RelayCommand]
    private async Task VoidPaymentAsync(LedgerLineRow? row)
    {
        if (row?.Line.PaymentId is not { } paymentId)
        {
            return;
        }

        var reason = await navigator.PromptAsync("Void payment", "Why is this payment voided? The balance goes back up. A manager must approve.", "Void");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var number = await RunAsync((sp, approvalId) => sp.GetRequiredService<CustomerPaymentHandler>().VoidPaymentAsync(
            new VoidPaymentCommand(paymentId, reason, approvalId)));
        if (number is not null)
        {
            await LoadAsync(_id);
            Notify.Show(NoticeKind.Success, $"Payment voided ({number}).");
        }
    }

    [RelayCommand]
    private async Task AdjustAsync()
    {
        var amountText = await navigator.PromptAsync("Adjust balance",
            "Amount to add to the utang (e.g. 1500 for an opening balance), or a negative amount to lower it. A manager must approve.", "Next", 20);
        if (string.IsNullOrWhiteSpace(amountText))
        {
            return;
        }

        if (!Numbers.TryParse(amountText, out var amount) || amount == 0)
        {
            ErrorMessage = "Enter an amount other than zero.";
            return;
        }

        var reason = await navigator.PromptAsync("Adjust balance", "Reason (e.g. Opening balance from the notebook)", "Save");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var id = _id;
        var balance = await RunAsync((sp, approvalId) => sp.GetRequiredService<CustomerPaymentHandler>().AdjustAsync(
            new AdjustBalanceCommand(id, amount, reason, approvalId)));
        if (!HasError)
        {
            await LoadAsync(id);
            Notify.Show(NoticeKind.Success, $"Balance adjusted. New balance {Numbers.Money(balance)}.");
        }
    }

    [RelayCommand]
    private async Task ShowStatementAsync()
    {
        var query = new StatementQuery(_id, DateOnly.FromDateTime(StatementFrom), DateOnly.FromDateTime(StatementTo),
            (StatementFilter)Math.Max(0, Filters.ToList().IndexOf(StatementFilterText)));
        var width = printerSettings.Get().PaperWidth;
        var statement = await RunAsync((sp, _) => sp.GetRequiredService<CustomerHandler>().StatementAsync(query));
        if (statement is null)
        {
            return;
        }

        _statement = statement;
        _document = CustomerDocuments.Statement(statement, width);
        PreviewText = string.Join('\n', ReceiptBuilder.ToText(_document));
    }

    [RelayCommand]
    private async Task PrintPreviewAsync()
    {
        if (_document is not null)
        {
            await ShowAndPrintAsync(_document, openDrawer: false);
        }
    }

    [RelayCommand]
    private async Task ExportStatementAsync()
    {
        if (_statement is not { } s)
        {
            ErrorMessage = "Show the statement first.";
            return;
        }

        var name = $"statement-{s.CustomerCode}-{s.From.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{s.To.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.csv";
        var csv = CustomerDocuments.StatementCsv(s);
        var saved = await RunAsync((_, _) => files.SaveTextFileAsync(name, csv));
        if (saved is not null)
        {
            InfoMessage = $"Saved to {saved}.";
        }
    }

    private async Task ShowAndPrintAsync(ReceiptDocument document, bool openDrawer)
    {
        _document = document;
        PreviewText = string.Join('\n', ReceiptBuilder.ToText(document));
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
            logger.LogWarning(ex, "Printing failed");
            ErrorMessage = "The printer did not respond. The slip is shown below; tap Print to try again.";
        }
    }
}
