using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.EServices;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>A big tile for one kind of service (Cash-in, Cash-out, Bank transfer, Load, Bills).</summary>
public sealed partial class ServiceKindTile(ServiceKind kind, string title, string icon) : ObservableObject
{
    public ServiceKind Kind { get; } = kind;

    public string Title { get; } = title;

    public string Icon { get; } = icon;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed record ServiceListRow(ServiceRow Service, bool CanVoidRight)
{
    public string Title => $"{Service.KindName} · {Service.ProviderName} · {Numbers.Money(Service.Amount)}"
                           + (Service.Status == ServiceTransactionStatus.Voided ? " · VOIDED" : string.Empty);

    public string Detail => $"{Service.LocalTime:MMM d h:mm tt} · {Service.Number} · {Service.MaskedAccount}"
                            + (Service.Reference is null ? string.Empty : $" · Ref {Service.Reference}")
                            + (Service.Fee == 0 ? string.Empty : $" · fee {Numbers.Money(Service.Fee)}")
                            + (Service.Commission == 0 ? string.Empty : $" · commission {Numbers.Money(Service.Commission)}")
                            + $" · {Service.UserName}"
                            + (Service.VoidReason is null ? string.Empty : $" · {Service.VoidReason}");

    public bool CanVoid => CanVoidRight && Service.IsToday && Service.Status == ServiceTransactionStatus.Done;
}

/// <summary>
/// Sell › E-wallet and bills: GCash/Maya cash-in and cash-out, bank transfer, load and bills payments (record-only; the store
/// does the transfer in its own app). Shows what to collect or give, prints the service slip and the fee's sales document.
/// </summary>
public sealed partial class ServicesViewModel(
    CommandRunner runner,
    INavigator navigator,
    ICurrentSession session,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<ServicesViewModel> logger) : PageViewModel(runner)
{
    private static readonly (string Title, ReportPeriod Period)[] PeriodOptions =
    [
        ("Today", ReportPeriod.Today), ("Yesterday", ReportPeriod.Yesterday), ("Last 7 days", ReportPeriod.Last7Days),
        ("This month", ReportPeriod.ThisMonth),
    ];

    private ServiceSettings _settings = ServiceSettings.Default;
    private IReadOnlyList<EServiceProvider> _providers = [];
    private readonly List<ReceiptDocument> _lastDocuments = [];
    private CancellationTokenSource? _quoteDelay;

    public ObservableCollection<ServiceKindTile> Kinds { get; } =
    [
        new(ServiceKind.CashIn, "Cash-in", Icons.EWallet),
        new(ServiceKind.CashOut, "Cash-out", Icons.CashDrawer),
        new(ServiceKind.BankTransfer, "Bank transfer", Symbols.AccountBalance),
        new(ServiceKind.Load, "Load", Symbols.Smartphone),
        new(ServiceKind.Bills, "Bills", Icons.Bills),
    ];

    public ObservableCollection<string> ProviderNames { get; } = [];

    public ObservableCollection<ServiceListRow> Rows { get; } = [];

    public IReadOnlyList<string> Periods { get; } = PeriodOptions.Select(p => p.Title).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCashOut), nameof(AccountLabel), nameof(ReferencePlaceholder))]
    public partial ServiceKind Kind { get; set; } = ServiceKind.CashIn;

    public bool IsCashOut => Kind == ServiceKind.CashOut;

    public string ReferencePlaceholder => Kind == ServiceKind.Load ? "Reference no. (optional)" : "Reference no. from the app's confirmation";

    public string AccountLabel => Kind switch
    {
        ServiceKind.Bills => "Account number on the bill",
        ServiceKind.BankTransfer => "Bank account number",
        ServiceKind.Load => "Mobile or account number to load",
        _ => "Customer's GCash / Maya mobile number",
    };

    [ObservableProperty]
    public partial string? SelectedProvider { get; set; }

    partial void OnSelectedProviderChanged(string? value) => QueueQuote(resetFee: true);

    [ObservableProperty]
    public partial string Account { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CustomerName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Amount { get; set; } = string.Empty;

    partial void OnAmountChanged(string value) => QueueQuote(resetFee: true);

    [ObservableProperty]
    public partial string Fee { get; set; } = string.Empty;

    partial void OnFeeChanged(string value)
    {
        if (!_settingFee)
        {
            QueueQuote(resetFee: false);
        }
    }

    private bool _settingFee;

    [ObservableProperty]
    public partial string Reference { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool WalletReceived { get; set; }

    [ObservableProperty]
    public partial string CashLine { get; set; } = "Enter the amount";

    [ObservableProperty]
    public partial string QuoteNote { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    [ObservableProperty]
    public partial string SelectedPeriod { get; set; } = "Today";

    partial void OnSelectedPeriodChanged(string value) => _ = LoadListAsync();

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanManage { get; set; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var current = session.Current;
        CanManage = current?.Has(Permissions.ServicesManage) == true;
        var settings = await RunAsync((sp, _) => sp.GetRequiredService<ServiceHandler>().GetSettingsAsync());
        if (settings is null)
        {
            return;
        }

        _settings = settings;
        SelectKind(Kinds.FirstOrDefault(k => k.Kind == Kind) ?? Kinds[0]);
        await LoadListAsync();
    }

    [RelayCommand]
    private void SelectKind(ServiceKindTile? tile)
    {
        if (tile is null)
        {
            return;
        }

        foreach (var k in Kinds)
        {
            k.IsSelected = k == tile;
        }

        Kind = tile.Kind;
        var wallets = _settings.Wallets.Where(w => w.Active).Select(w => w.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _providers = _settings.Providers.Where(p => p.Kind == tile.Kind && p.Active && wallets.Contains(p.WalletCode)).ToList();
        ProviderNames.Clear();
        foreach (var p in _providers)
        {
            ProviderNames.Add(p.Name);
        }

        SelectedProvider = ProviderNames.FirstOrDefault();
        WalletReceived = false;
        QueueQuote(resetFee: true);
    }

    private EServiceProvider? Provider => _providers.FirstOrDefault(p => p.Name == SelectedProvider);

    private void QueueQuote(bool resetFee)
    {
        _quoteDelay?.Cancel();
        var cts = _quoteDelay = new CancellationTokenSource();
        _ = QuoteAfterAsync(resetFee, cts.Token);
    }

    private async Task QuoteAfterAsync(bool resetFee, CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (Provider is not { } provider || !Numbers.TryParse(Amount, out var amount) || amount <= 0)
        {
            CashLine = "Enter the amount";
            QuoteNote = string.Empty;
            return;
        }

        decimal? fee = !resetFee && Numbers.TryParse(Fee, out var typed) ? typed : null;
        var (quote, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<ServiceHandler>().QuoteAsync(provider.Code, amount, fee));
        if (quote is null || ct.IsCancellationRequested)
        {
            return;
        }

        if (resetFee)
        {
            _settingFee = true;
            Fee = quote.Fee.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            _settingFee = false;
        }

        CashLine = quote.Kind == ServiceKind.CashOut
            ? $"Give {Numbers.Money(quote.Give)}" + (quote.Collect > 0 ? $" · collect fee {Numbers.Money(quote.Collect)}" : string.Empty)
            : $"Collect {Numbers.Money(quote.Collect)}";
        var wallet = _settings.Wallet(provider.WalletCode)?.Name ?? provider.WalletCode;
        QuoteNote = $"{wallet} balance {Numbers.Money(quote.WalletBalance)}"
                    + (quote.Commission > 0 ? $" · commission {Numbers.Money(quote.Commission)}" : string.Empty)
                    + (quote.FeeDeducted && quote.Fee > 0 ? " · fee taken from the cash given" : string.Empty);
    }

    [RelayCommand]
    private async Task DoneAsync()
    {
        SlipText = null;
        if (Provider is not { } provider)
        {
            ErrorMessage = "Choose the service.";
            return;
        }

        if (!Numbers.TryParse(Amount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Type the amount.";
            return;
        }

        decimal? fee = null;
        if (!string.IsNullOrWhiteSpace(Fee))
        {
            if (!Numbers.TryParse(Fee, out var f) || f < 0)
            {
                ErrorMessage = "Type the fee, or 0.";
                return;
            }

            fee = f;
        }

        var command = new RecordServiceCommand(provider.Code, Account, string.IsNullOrWhiteSpace(CustomerName) ? null : CustomerName.Trim(), amount, fee,
            string.IsNullOrWhiteSpace(Reference) ? null : Reference.Trim(), WalletReceived);
        var width = printerSettings.Get().PaperWidth;
        var result = await RunAsync(async (sp, approvalId) =>
        {
            var r = await sp.GetRequiredService<ServiceHandler>().RecordAsync(command with { ApprovalId = approvalId }, width);
            var feeDoc = r.FeeSaleId is { } saleId ? await sp.GetRequiredService<CheckoutHandler>().GetReceiptAsync(saleId, width) : null;
            return (r, feeDoc);
        });
        if (result.r is not { } done)
        {
            return;
        }

        _lastDocuments.Clear();
        _lastDocuments.Add(done.Slip);
        if (result.feeDoc is { } feeDocument)
        {
            _lastDocuments.Add(feeDocument);
        }

        InfoMessage = done.Give > 0 ? $"Done: {done.Number}. Give {Numbers.Money(done.Give)}." : $"Done: {done.Number}. Collected {Numbers.Money(done.Collect)}.";
        SlipText = DocumentOutput.Text(done.Slip);
        ErrorMessage = await PrintAllAsync(openDrawer: true);
        Account = CustomerName = Amount = Reference = string.Empty;
        WalletReceived = false;
        await LoadListAsync();
    }

    [RelayCommand]
    private async Task PrintAgainAsync() => ErrorMessage = await PrintAllAsync(openDrawer: false);

    private async Task<string?> PrintAllAsync(bool openDrawer)
    {
        string? error = null;
        var first = true;
        foreach (var doc in _lastDocuments)
        {
            error ??= await DocumentOutput.PrintAsync(printer, logger, doc, openDrawer && first);
            first = false;
        }

        return error;
    }

    [RelayCommand]
    private async Task LoadListAsync()
    {
        var period = PeriodOptions.FirstOrDefault(p => p.Title == SelectedPeriod).Period;
        var search = string.IsNullOrWhiteSpace(Search) ? null : Search.Trim();
        var list = await RunAsync(async (sp, _) =>
        {
            var (from, to) = await sp.GetRequiredService<ReportsHandler>().ResolveAsync(period == 0 ? ReportPeriod.Today : period);
            return await sp.GetRequiredService<ServiceHandler>().ListAsync(from, to, search);
        });
        if (list is null)
        {
            return;
        }

        var canVoid = session.Current?.Has(Permissions.ServicesVoid) == true || session.Current?.Has(Permissions.ServicesSell) == true;
        Summary = $"{list.Count} services · {Numbers.Money(list.Amount)} handled · income {Numbers.Money(list.Income)}"
                  + (list.Commissions > 0 ? $" (fees {Numbers.Money(list.Fees)}, commissions {Numbers.Money(list.Commissions)})" : string.Empty);
        Rows.Clear();
        foreach (var r in list.Rows)
        {
            Rows.Add(new ServiceListRow(r, canVoid));
        }
    }

    [RelayCommand]
    private async Task VoidAsync(ServiceListRow? row)
    {
        if (row is null || !row.CanVoid)
        {
            return;
        }

        var reason = await navigator.PromptAsync("Void service",
            "Why is this voided? Reverse the transfer in the wallet app first. The drawer and wallet are put back.", "Void");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var id = row.Service.Id;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ServiceHandler>().VoidAsync(new VoidServiceCommand(id, reason, approvalId))))
        {
            InfoMessage = row.Service.Kind == ServiceKind.CashOut
                ? $"Voided. Take back {Numbers.Money(row.Service.Give)} from the customer."
                : $"Voided. Give back {Numbers.Money(row.Service.Amount)}" + (row.Service.Fee > 0 ? $" and the fee {Numbers.Money(row.Service.Fee)}." : ".");
            await LoadListAsync();
        }
    }

    [RelayCommand]
    private async Task ReprintAsync(ServiceListRow? row)
    {
        if (row is null)
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var id = row.Service.Id;
        var slip = await RunAsync((sp, _) => sp.GetRequiredService<ServiceHandler>().GetSlipAsync(id, width));
        if (slip is not null)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: false);
        }
    }

    [RelayCommand]
    private async Task ShowNumberAsync(ServiceListRow? row)
    {
        if (row is null)
        {
            return;
        }

        var id = row.Service.Id;
        var number = await RunAsync((sp, approvalId) => sp.GetRequiredService<ServiceHandler>().RevealAccountAsync(id, approvalId));
        if (number is not null)
        {
            await navigator.AlertAsync(row.Service.Number, $"Full number: {number}");
        }
    }

    [RelayCommand]
    private Task OpenWalletsAsync() => navigator.GoToAsync(Routes.ServiceWallets);
}
