using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>Home: who is signed in, the menu they may use and sync status.</summary>
public sealed partial class HomeViewModel : PageViewModel
{
    private readonly ICloudHealthProbe _health;
    private readonly ICurrentSession _session;
    private readonly INavigator _navigator;

    public HomeViewModel(CommandRunner runner, ICloudHealthProbe health, ICurrentSession session, INavigator navigator,
        IAppEnvironment environment)
        : base(runner)
    {
        _health = health;
        _session = session;
        _navigator = navigator;
        // Windows reports four parts (0.4.0.0); show the X.Y.Z display version.
        var parts = environment.AppVersion.Split('.');
        VersionText = $"Version {(parts.Length == 4 && parts[3] == "0" ? string.Join('.', parts[..3]) : environment.AppVersion)}";
        Tick();
    }

    public string VersionText { get; }

    /// <summary>Local date and time on the header, e.g. "Sat, Dec 12, 2026 · 7:12 PM"; the page ticks it.</summary>
    [ObservableProperty]
    public partial string Clock { get; set; } = string.Empty;

    public void Tick() => Clock = DateTime.Now.ToString("ddd, MMM d, yyyy · h:mm tt", System.Globalization.CultureInfo.CurrentCulture);

    [ObservableProperty]
    public partial string BusinessName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int PendingOutboxCount { get; set; }

    [ObservableProperty]
    public partial string ApiStatus { get; set; } = "Checking…";

    [ObservableProperty]
    public partial bool IsApiReachable { get; set; }

    [ObservableProperty]
    public partial string? CloudWarning { get; set; }

    // Menu visibility only; every command re-checks the permission in the Application layer.
    [ObservableProperty]
    public partial bool CanManageUsers { get; set; }

    /// <summary>May unlock users but not manage them (Manager): gets the "Unlock users" screen.</summary>
    [ObservableProperty]
    public partial bool CanOnlyUnlockUsers { get; set; }

    [ObservableProperty]
    public partial bool CanManageRoles { get; set; }

    [ObservableProperty]
    public partial bool CanManageBusiness { get; set; }

    [ObservableProperty]
    public partial bool CanEditSettings { get; set; }

    [ObservableProperty]
    public partial bool CanViewAudit { get; set; }

    [ObservableProperty]
    public partial bool CanLinkAccount { get; set; }

    [ObservableProperty]
    public partial bool CanManageCatalog { get; set; }

    [ObservableProperty]
    public partial bool CanViewStock { get; set; }

    [ObservableProperty]
    public partial bool CanUseStockDocuments { get; set; }

    [ObservableProperty]
    public partial bool CanSell { get; set; }

    [ObservableProperty]
    public partial bool CanViewCustomers { get; set; }

    [ObservableProperty]
    public partial bool CanViewSuppliers { get; set; }

    [ObservableProperty]
    public partial bool CanRecordExpenses { get; set; }

    [ObservableProperty]
    public partial bool CanViewReports { get; set; }

    [ObservableProperty]
    public partial bool CanViewBirReports { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBusinessCard))]
    public partial bool CanSeeProfit { get; set; }

    public bool HasBusinessCard => CanViewSuppliers || CanRecordExpenses || CanViewReports || CanViewBirReports;

    /// <summary>Owner tile: today's sales and gross profit (reports.profit only); null hides it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTodayTile))]
    public partial string? TodayTile { get; set; }

    public bool HasTodayTile => TodayTile is not null;

    /// <summary>Managers' card: total utang and the top debtors; null hides the card.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUtangSummary))]
    public partial string? UtangSummary { get; set; }

    public bool HasUtangSummary => UtangSummary is not null;

    /// <summary>"Shift 3 open since 8:02 AM (Ana)" or "No shift open".</summary>
    [ObservableProperty]
    public partial string ShiftSummary { get; set; } = string.Empty;

    /// <summary>Reminder when an earlier business day has no Z-reading.</summary>
    [ObservableProperty]
    public partial string? MissedZ { get; set; }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var current = _session.Current;
        UserName = current?.DisplayName ?? string.Empty;
        CanManageUsers = current?.Has(Permissions.UsersManage) == true;
        CanOnlyUnlockUsers = !CanManageUsers && current?.Has(Permissions.SecurityUnlockUser) == true;
        CanManageRoles = current?.Has(Permissions.RolesManage) == true;
        CanManageBusiness = current?.Has(Permissions.BusinessEdit) == true || current?.Has(Permissions.BranchesManage) == true;
        CanEditSettings = current?.Has(Permissions.SettingsEdit) == true;
        CanViewAudit = current?.Has(Permissions.AuditView) == true;
        CanLinkAccount = current?.Has(Permissions.BusinessLink) == true;
        CanManageCatalog = current?.Has(Permissions.CatalogManage) == true;
        CanViewStock = current?.Has(Permissions.InventoryView) == true;
        CanSell = current?.Has(Permissions.SalesSell) == true;
        CanViewCustomers = current?.Has(Permissions.CustomersView) == true;
        CanViewSuppliers = current?.Has(Permissions.SuppliersView) == true;
        CanRecordExpenses = current?.Has(Permissions.ExpensesRecord) == true;
        CanViewReports = current?.Has(Permissions.ReportsView) == true;
        CanViewBirReports = current?.Has(Permissions.BirReports) == true;
        CanSeeProfit = current?.Has(Permissions.ReportsProfit) == true;
        OnPropertyChanged(nameof(HasBusinessCard));
        var showUtang = current?.Has(Permissions.CustomersManage) == true;
        CanUseStockDocuments = current?.Has(Permissions.InventoryReceive) == true || current?.Has(Permissions.InventoryAdjust) == true
                               || current?.Has(Permissions.InventoryCount) == true;

        var loaded = await RunAsync(async (sp, _) =>
        {
            var summary = await sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync();
            var link = await sp.GetRequiredService<DeviceCloudLinkHandler>().GetStatusAsync();
            return (summary, link);
        });
        if (loaded.summary is not null)
        {
            BusinessName = loaded.summary.BusinessName;
            BranchName = loaded.summary.BranchName;
            PendingOutboxCount = loaded.summary.PendingOutboxCount;
        }

        ShiftSummary = string.Empty;
        MissedZ = null;
        if (CanSell)
        {
            var (shift, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<UniversalPOS.Application.Cash.ShiftHandler>().GetStatusAsync());
            if (shift is not null)
            {
                ShiftSummary = shift.Open is { } open
                    ? $"Shift {open.Number} open since {open.OpenedAtLocal:h:mm tt} ({open.OpenedByName})"
                    : shift.Settings.ShiftRequired ? "No shift open: open one in Cash drawer before selling." : "No shift open.";
                MissedZ = shift.MissedZ;
            }
        }

        UtangSummary = null;
        if (showUtang)
        {
            var (utang, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<UniversalPOS.Application.Customers.CustomerHandler>().SummaryAsync(3));
            if (utang is { CustomersOwing: > 0 })
            {
                UtangSummary = $"Utang: {Numbers.Money(utang.TotalOwed)} from {utang.CustomersOwing} customers"
                               + (utang.Aging.Days31To60 + utang.Aging.Days61To90 + utang.Aging.Over90 > 0
                                   ? $" · over 30 days {Numbers.Money(utang.Aging.Days31To60 + utang.Aging.Days61To90 + utang.Aging.Over90)}"
                                   : string.Empty)
                               + "\nTop: " + string.Join(", ", utang.TopDebtors.Select(d => $"{d.Name} {Numbers.Money(d.Balance)}"));
            }
        }

        TodayTile = null;
        if (CanSeeProfit && CanViewReports)
        {
            var (today, _) = await Runner.RunAsync(async (sp, _) =>
            {
                var reports = sp.GetRequiredService<UniversalPOS.Application.Reports.ReportsHandler>();
                var (from, to) = await reports.ResolveAsync(UniversalPOS.Application.Reports.ReportPeriod.Today);
                return await reports.DashboardAsync(from, to);
            });
            if (today is not null)
            {
                TodayTile = $"Today: sales {Numbers.Money(today.SalesWithVat)} ({today.SalesCount}) · gross profit {Numbers.Money(today.GrossProfit)}"
                            + $" · expenses {Numbers.Money(today.Expenses)}";
            }
        }

        CloudWarning = loaded.link switch
        {
            { IsReadOnly: true } => "This device was removed from the cloud account. It is now read-only. Contact the owner.",
            { RevokedAt: not null } => "This device was removed from the cloud account. It becomes read-only soon. Contact the owner.",
            _ => null,
        };

        ApiStatus = "Checking…";
        var result = await _health.CheckAsync();
        IsApiReachable = result.IsReachable;
        ApiStatus = result.State switch
        {
            CloudReachabilityState.Reachable => "Online — cloud API reachable",
            CloudReachabilityState.ApiUnhealthy => "Cloud API is up but not healthy",
            CloudReachabilityState.NotConfigured => "Cloud API address not configured",
            _ => "Offline — working locally",
        };
    }

    [RelayCommand]
    private Task GoAsync(string route) => _navigator.GoToAsync(route);

    [RelayCommand]
    private Task GoBirReportsAsync() =>
        _navigator.GoToAsync(Routes.Reports, new Dictionary<string, object> { [Routes.TypeParameter] = ReportsViewModel.BirMode });

    /// <summary>The session screens show the lock screen when the session locks.</summary>
    [RelayCommand]
    private Task LockAsync() => RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().LockAsync());

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (await _navigator.ConfirmAsync("Sign out", "Sign out of this device?"))
        {
            await RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
        }
    }
}
