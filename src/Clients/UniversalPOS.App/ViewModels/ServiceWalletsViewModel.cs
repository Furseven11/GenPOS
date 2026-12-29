using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Domain.EServices;

namespace UniversalPOS.App.ViewModels;

public sealed record WalletListRow(ServiceWalletRow Wallet)
{
    public string Title => Wallet.Name;

    public string Balance => Numbers.Money(Wallet.Balance);

    public string Detail => (Wallet.LowBalance > 0 ? $"Warn below {Numbers.Money(Wallet.LowBalance)}" : "No low-balance warning")
                            + (Wallet.UpdatedLocal is { } t ? $" · last change {t:MMM d h:mm tt}" : string.Empty)
                            + (Wallet.Active ? string.Empty : " · hidden");

    public bool IsLow => Wallet.IsLow;
}

public sealed record WalletEntryListRow(ServiceWalletEntryRow Entry)
{
    public string Title => $"{Entry.Text} {Numbers.Money(Entry.Amount)} → {Numbers.Money(Entry.BalanceAfter)}";

    public string Detail => $"{Entry.LocalTime:MMM d h:mm tt}" + (Entry.Number is null ? string.Empty : $" · {Entry.Number}")
                            + (Entry.Reason is null ? string.Empty : $" · {Entry.Reason}") + $" · {Entry.UserName}";
}

/// <summary>Store wallets (float) with top up, withdraw and reconcile; the fee table, load commissions and the list of services.</summary>
public sealed partial class ServiceWalletsViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<ServiceWalletsViewModel> logger) : PageViewModel(runner)
{
    private const string FromDrawer = "Cash from / to this drawer (prints a cash slip)";
    private const string Outside = "Outside the drawer (bank, owner, another wallet)";

    private ServiceSettings _settings = ServiceSettings.Default;

    public ObservableCollection<WalletListRow> Wallets { get; } = [];

    public ObservableCollection<WalletEntryListRow> Entries { get; } = [];

    public ObservableCollection<string> FeeLines { get; } = [];

    public ObservableCollection<string> ServiceLines { get; } = [];

    /// <summary>The part the menu opened; null shows everything.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHeading), nameof(ShowServices), nameof(ShowWallets), nameof(ShowSettings))]
    public partial ServiceTool? Tool { get; set; }

    public bool ShowHeading => Tool is null;

    public bool ShowServices => Tool is null or ServiceTool.Products;

    public bool ShowWallets => Tool is null or ServiceTool.Stock;

    public bool ShowSettings => Tool is null or ServiceTool.Settings;

    [ObservableProperty]
    public partial string EntriesTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CashOutFeeDeducted { get; set; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var result = await RunAsync(async (sp, _) =>
        {
            var h = sp.GetRequiredService<ServiceHandler>();
            return (await h.GetSettingsAsync(), await h.ListWalletsAsync());
        });
        if (result.Item1 is not { } settings)
        {
            return;
        }

        _settings = settings;
        CashOutFeeDeducted = settings.CashOutFeeDeducted;
        Wallets.Clear();
        foreach (var w in result.Item2!)
        {
            Wallets.Add(new WalletListRow(w));
        }

        FeeLines.Clear();
        foreach (var f in settings.Fees.OrderBy(f => f.Kind))
        {
            FeeLines.Add(FeeText(f));
        }

        ServiceLines.Clear();
        foreach (var g in settings.Providers.Where(p => p.Active).GroupBy(p => p.Kind).OrderBy(g => g.Key))
        {
            ServiceLines.Add($"{ServiceSettings.KindName(g.Key)}: " + string.Join(", ", g.Select(p =>
                p.Name + (p.CommissionPercent > 0 ? $" ({p.CommissionPercent:0.##}% commission)" : string.Empty))));
        }
    }

    private static string FeeText(ServiceFeeRule f)
    {
        var who = ServiceSettings.KindName(f.Kind) + (f.ProviderCode is null ? string.Empty : $" ({f.ProviderCode})");
        if (f.Percent > 0)
        {
            return $"{who}: {f.Percent:0.##}% of the amount, at least {Numbers.Money(f.Minimum)}";
        }

        if (f.BaseFee == 0 && f.StepFee == 0)
        {
            return $"{who}: no fee";
        }

        return f.StepFee > 0
            ? $"{who}: {Numbers.Money(f.BaseFee)} up to {Numbers.Money(f.BaseUpTo)}, then {Numbers.Money(f.StepFee)} per {Numbers.Money(f.Step)} or part"
            : $"{who}: {Numbers.Money(f.BaseFee)} flat";
    }

    [RelayCommand]
    private async Task TopUpAsync(WalletListRow? row) => await MoveAsync(row, true);

    [RelayCommand]
    private async Task WithdrawAsync(WalletListRow? row) => await MoveAsync(row, false);

    private async Task MoveAsync(WalletListRow? row, bool topUp)
    {
        if (row is null)
        {
            return;
        }

        var source = await navigator.ChooseAsync(topUp ? $"Top up {row.Title} from" : $"Withdraw from {row.Title} to", [FromDrawer, Outside]);
        if (source is null)
        {
            return;
        }

        var text = await navigator.PromptAsync(topUp ? "Top up" : "Withdraw", "Amount ₱", "Next", 15);
        if (!Numbers.TryParse(text, out var amount) || amount <= 0)
        {
            return;
        }

        var note = await navigator.PromptAsync("Note", "Note (optional, e.g. load retailer, bank ref):", "Save", 100);
        var command = new WalletMoveCommand(row.Wallet.Code, topUp, amount, source == FromDrawer ? ServiceFloatSource.Drawer : ServiceFloatSource.Outside,
            note);
        var width = printerSettings.Get().PaperWidth;
        var result = await RunAsync(async (sp, approvalId) =>
            (Done: true, Slip: await sp.GetRequiredService<ServiceHandler>().MoveWalletAsync(command with { ApprovalId = approvalId }, width)));
        if (!result.Done)
        {
            return;
        }

        Notify.Show(NoticeKind.Success, topUp ? $"{row.Title} topped up {Numbers.Money(amount)}." : $"Withdrew {Numbers.Money(amount)} from {row.Title}.");
        if (result.Slip is { } slip)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip.Slip, openDrawer: true);
        }

        await LoadAsync();
    }

    [RelayCommand]
    private async Task ReconcileAsync(WalletListRow? row)
    {
        if (row is null)
        {
            return;
        }

        var text = await navigator.PromptAsync($"Reconcile {row.Title}", $"POS shows {row.Balance}. What does the wallet app show now? ₱", "Next", 15);
        if (!Numbers.TryParse(text, out var appBalance))
        {
            return;
        }

        var reason = await navigator.PromptAsync("Reason", "Why is it different? (e.g. unrecorded load, bank charge)", "Save");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var code = row.Wallet.Code;
        var difference = await RunAsync(async (sp, approvalId) =>
            (Done: true, Value: await sp.GetRequiredService<ServiceHandler>().ReconcileAsync(new ReconcileWalletCommand(code, appBalance, reason, approvalId))));
        if (difference.Done)
        {
            Notify.Show(NoticeKind.Success, $"{row.Title} reconciled ({(difference.Value > 0 ? "+" : string.Empty)}{Numbers.Money(difference.Value)}).");
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task HistoryAsync(WalletListRow? row)
    {
        if (row is null)
        {
            return;
        }

        var code = row.Wallet.Code;
        var entries = await RunAsync((sp, _) => sp.GetRequiredService<ServiceHandler>().ListWalletEntriesAsync(code));
        if (entries is null)
        {
            return;
        }

        EntriesTitle = $"{row.Title}: latest changes";
        Entries.Clear();
        foreach (var e in entries)
        {
            Entries.Add(new WalletEntryListRow(e));
        }
    }

    [RelayCommand]
    private async Task EditFeeAsync()
    {
        var kinds = Enum.GetValues<ServiceKind>().ToDictionary(ServiceSettings.KindName);
        var chosen = await navigator.ChooseAsync("Fee for which service?", kinds.Keys.ToList());
        if (chosen is null)
        {
            return;
        }

        var kind = kinds[chosen];
        var style = await navigator.ChooseAsync("Fee type", ["Per bracket (₱ up to an amount, then ₱ per step)", "Percentage with a minimum", "No fee"]);
        ServiceFeeRule rule;
        if (style is null)
        {
            return;
        }

        if (style.StartsWith("No", StringComparison.Ordinal))
        {
            rule = new ServiceFeeRule(kind, null, 0, 0, 0, 0);
        }
        else if (style.StartsWith("Percentage", StringComparison.Ordinal))
        {
            if (await AskAsync("Percent of the amount (e.g. 1.5)") is not { } percent || await AskAsync("Minimum fee ₱") is not { } minimum)
            {
                return;
            }

            rule = new ServiceFeeRule(kind, null, 0, 0, 0, 0, percent, minimum);
        }
        else
        {
            if (await AskAsync("Fee ₱ for the first bracket (e.g. 10)") is not { } baseFee
                || await AskAsync("First bracket covers up to ₱ (e.g. 500)") is not { } upTo
                || await AskAsync("Then add ₱ (e.g. 10; 0 = flat fee)") is not { } stepFee
                || await AskAsync("for every ₱ or part of it (e.g. 500)") is not { } step)
            {
                return;
            }

            rule = new ServiceFeeRule(kind, null, baseFee, upTo, stepFee, step);
        }

        await SaveAsync(s => s with { Fees = [.. s.Fees.Where(f => !(f.Kind == kind && f.ProviderCode is null)), rule] }, "Fee saved.");
    }

    [RelayCommand]
    private async Task SetCommissionAsync()
    {
        var loads = _settings.Providers.Where(p => p.Kind == ServiceKind.Load && p.Active).ToList();
        var chosen = await navigator.ChooseAsync("Commission for which load?", loads.Select(p => p.Name).ToList());
        if (loads.FirstOrDefault(p => p.Name == chosen) is not { } provider || await AskAsync($"{provider.Name}: commission % (e.g. 5)") is not { } percent)
        {
            return;
        }

        await SaveAsync(s => s with { Providers = s.Providers.Select(p => p.Code == provider.Code ? p with { CommissionPercent = percent } : p).ToList() },
            "Commission saved.");
    }

    [RelayCommand]
    private async Task AddServiceAsync()
    {
        var name = await navigator.PromptAsync("New service", "Name (e.g. ShopeePay, BATELEC II, Converge):", "Next", 50);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var kinds = Enum.GetValues<ServiceKind>().ToDictionary(ServiceSettings.KindName);
        var kind = await navigator.ChooseAsync("Kind of service", kinds.Keys.ToList());
        var walletName = await navigator.ChooseAsync("Paid from / into which wallet?", _settings.Wallets.Where(w => w.Active).Select(w => w.Name).ToList());
        if (kind is null || _settings.Wallets.FirstOrDefault(w => w.Name == walletName) is not { } wallet)
        {
            return;
        }

        var code = Code(name, _settings.Providers.Select(p => p.Code));
        await SaveAsync(s => s with { Providers = [.. s.Providers, new EServiceProvider(code, name.Trim(), kinds[kind], wallet.Code)] }, $"{name.Trim()} added.");
    }

    [RelayCommand]
    private async Task HideServiceAsync()
    {
        var active = _settings.Providers.Where(p => p.Active).ToList();
        var chosen = await navigator.ChooseAsync("Hide which service?", active.Select(p => $"{ServiceSettings.KindName(p.Kind)}: {p.Name}").ToList());
        if (active.FirstOrDefault(p => $"{ServiceSettings.KindName(p.Kind)}: {p.Name}" == chosen) is not { } provider)
        {
            return;
        }

        await SaveAsync(s => s with { Providers = s.Providers.Select(p => p.Code == provider.Code ? p with { Active = false } : p).ToList() },
            $"{provider.Name} hidden.");
    }

    [RelayCommand]
    private async Task AddWalletAsync()
    {
        var name = await navigator.PromptAsync("New wallet", "Name (e.g. Store GoTyme, Load wallet 2):", "Next", 50);
        if (string.IsNullOrWhiteSpace(name) || await AskAsync("Warn when the balance is below ₱ (0 = never)") is not { } low)
        {
            return;
        }

        var code = Code(name, _settings.Wallets.Select(w => w.Code));
        await SaveAsync(s => s with { Wallets = [.. s.Wallets, new ServiceWalletSetting(code, name.Trim(), low)] }, $"{name.Trim()} added.");
    }

    [RelayCommand]
    private async Task SetLowBalanceAsync(WalletListRow? row)
    {
        if (row is null || await AskAsync($"{row.Title}: warn when below ₱ (0 = never)") is not { } low)
        {
            return;
        }

        await SaveAsync(s => s with { Wallets = s.Wallets.Select(w => w.Code == row.Wallet.Code ? w with { LowBalance = low } : w).ToList() },
            "Warning saved.");
    }

    [RelayCommand]
    private async Task ToggleCashOutFeeAsync() =>
        await SaveAsync(s => s with { CashOutFeeDeducted = !s.CashOutFeeDeducted },
            _settings.CashOutFeeDeducted ? "Cash-out fee is now collected on top." : "Cash-out fee is now taken from the cash given.");

    private async Task<decimal?> AskAsync(string message)
    {
        var text = await navigator.PromptAsync("Services", message, "OK", 15);
        return Numbers.TryParse(text, out var value) && value >= 0 ? value : null;
    }

    private static string Code(string name, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stem = new string(name.Trim().ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(16).ToArray());
        if (stem.Length == 0)
        {
            stem = "SVC";
        }

        var code = stem;
        for (var i = 2; used.Contains(code); i++)
        {
            code = stem + "-" + i.ToString(CultureInfo.InvariantCulture);
        }

        return code;
    }

    private async Task SaveAsync(Func<ServiceSettings, ServiceSettings> change, string done)
    {
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            var handler = sp.GetRequiredService<ServiceHandler>();
            await handler.SaveSettingsAsync(new SaveServiceSettingsCommand(change(await handler.GetSettingsAsync()), approvalId));
        });
        if (ok)
        {
            InfoMessage = done;
            await LoadAsync();
        }
    }
}
