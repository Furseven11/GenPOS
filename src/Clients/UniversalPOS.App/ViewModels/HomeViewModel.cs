using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Inventory;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>Home: who is signed in, the menu they may use and sync status.</summary>
public sealed partial class HomeViewModel : PageViewModel
{
    private readonly ICloudHealthProbe _health;
    private readonly ICurrentSession _session;
    private readonly INavigator _navigator;
    private readonly UniversalPOS.App.Services.AutoBackupService _autoBackup;

    public HomeViewModel(CommandRunner runner, ICloudHealthProbe health, ICurrentSession session, INavigator navigator,
        IAppEnvironment environment, UniversalPOS.App.Services.Updates.UpdateCenter updates, UniversalPOS.App.Services.AutoBackupService autoBackup,
        UniversalPOS.App.Services.Sync.SyncCenter sync)
        : base(runner)
    {
        Sync = sync;
        _autoBackup = autoBackup;
        Updates = updates;
        _health = health;
        _session = session;
        _navigator = navigator;
        // Windows reports four parts (0.4.0.0); show the X.Y.Z display version.
        VersionText = $"Version {environment.DisplayVersion}";
        Tick();
    }

    public string VersionText { get; }

    /// <summary>App updates: Home banner and the Settings "App updates" card.</summary>
    public UniversalPOS.App.Services.Updates.UpdateCenter Updates { get; }

    /// <summary>Upload to the cloud (Sprint 10): the Home "not synced" warning.</summary>
    public UniversalPOS.App.Services.Sync.SyncCenter Sync { get; }

    [RelayCommand]
    private Task OpenSyncAsync() => _navigator.GoToAsync(Routes.Sync);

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

    /// <summary>The plan ends soon, has ended or is suspended (Sprint 11); null hides the banner.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlanNotice))]
    public partial string? PlanNoticeTitle { get; set; }

    [ObservableProperty]
    public partial string PlanNotice { get; set; } = string.Empty;

    public bool HasPlanNotice => PlanNoticeTitle is not null;

    // Menu visibility only; every command re-checks the permission in the Application layer.
    [ObservableProperty]
    public partial bool CanManageUsers { get; set; }

    /// <summary>May unlock users but not manage them (Manager): gets the "Unlock users" screen.</summary>
    [ObservableProperty]
    public partial bool CanOnlyUnlockUsers { get; set; }

    [ObservableProperty]
    public partial bool CanManageRoles { get; set; }

    /// <summary>"What does this store sell?" (docs/SPRINT-12.md §1).</summary>
    [ObservableProperty]
    public partial bool CanChooseModules { get; set; }

    [ObservableProperty]
    public partial bool CanManageBusiness { get; set; }

    [ObservableProperty]
    public partial bool CanEditSettings { get; set; }

    [ObservableProperty]
    public partial bool CanViewAudit { get; set; }

    [ObservableProperty]
    public partial bool CanLinkAccount { get; set; }

    [ObservableProperty]
    public partial bool IsOwner { get; set; }

    [ObservableProperty]
    public partial bool CanBackup { get; set; }

    [ObservableProperty]
    public partial bool CanManageCatalog { get; set; }

    [ObservableProperty]
    public partial bool CanViewStock { get; set; }

    [ObservableProperty]
    public partial bool CanReceive { get; set; }

    /// <summary>The business has another store to send stock to (docs/SPRINT-13.md).</summary>
    [ObservableProperty]
    public partial bool CanTransfer { get; set; }

    [ObservableProperty]
    public partial bool CanSell { get; set; }

    [ObservableProperty]
    public partial bool CanViewCustomers { get; set; }

    [ObservableProperty]
    public partial bool CanViewSuppliers { get; set; }

    [ObservableProperty]
    public partial bool CanViewReports { get; set; }

    [ObservableProperty]
    public partial bool CanViewBirReports { get; set; }

    [ObservableProperty]
    public partial bool CanSeeProfit { get; set; }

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

    /// <summary>"Magandang umaga, Ana" by local time of day.</summary>
    [ObservableProperty]
    public partial string Greeting { get; set; } = string.Empty;

    // Home KPI cards (reports.view); profit only with reports.profit.
    [ObservableProperty]
    public partial bool HasKpis { get; set; }

    [ObservableProperty]
    public partial string KpiSales { get; set; } = "—";

    [ObservableProperty]
    public partial string KpiSalesNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string KpiProfit { get; set; } = "—";

    [ObservableProperty]
    public partial string KpiProfitNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string KpiUtang { get; set; } = "—";

    [ObservableProperty]
    public partial string KpiUtangNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string KpiStock { get; set; } = "—";

    [ObservableProperty]
    public partial string KpiStockNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasTopProducts { get; set; }

    public System.Collections.ObjectModel.ObservableCollection<HomeTopProduct> TopProducts { get; } = [];

    public System.Collections.ObjectModel.ObservableCollection<HomeAttention> Attention { get; } = [];

    private static string GreetingFor(DateTime now, string name)
    {
        var part = now.Hour switch
        {
            < 12 => "Magandang umaga",
            < 18 => "Magandang hapon",
            _ => "Magandang gabi",
        };
        var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is null ? part + "!" : $"{part}, {first}!";
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var current = _session.Current;
        UserName = current?.DisplayName ?? string.Empty;
        Greeting = GreetingFor(DateTime.Now, UserName);
        CanManageUsers = current?.Has(Permissions.UsersManage) == true;
        CanOnlyUnlockUsers = !CanManageUsers && current?.Has(Permissions.SecurityUnlockUser) == true;
        CanManageRoles = current?.Has(Permissions.RolesManage) == true;
        CanChooseModules = current?.Has(Permissions.BusinessEdit) == true;
        CanManageBusiness = current?.Has(Permissions.BusinessEdit) == true || current?.Has(Permissions.BranchesManage) == true;
        CanEditSettings = current?.Has(Permissions.SettingsEdit) == true;
        CanViewAudit = current?.Has(Permissions.AuditView) == true;
        IsOwner = current?.IsOwner == true;
        CanLinkAccount = current?.Has(Permissions.BusinessLink) == true;
        CanBackup = current?.Has(Permissions.BackupExport) == true || current?.Has(Permissions.BackupRestore) == true;
        CanManageCatalog = current?.Has(Permissions.CatalogManage) == true;
        CanViewStock = current?.Has(Permissions.InventoryView) == true;
        CanSell = current?.Has(Permissions.SalesSell) == true;
        CanViewCustomers = current?.Has(Permissions.CustomersView) == true;
        CanViewSuppliers = current?.Has(Permissions.SuppliersView) == true;
        CanViewReports = current?.Has(Permissions.ReportsView) == true;
        CanViewBirReports = current?.Has(Permissions.BirReports) == true;
        CanSeeProfit = current?.Has(Permissions.ReportsProfit) == true;
        if (AppChrome.Current is { } chrome)
        {
            await chrome.RefreshModulesAsync();
        }

        ShowBusinesses();
        Settings = SettingSections();
        var showUtang = current?.Has(Permissions.CustomersManage) == true;
        CanReceive = current?.Has(Permissions.InventoryReceive) == true;

        // The screen stands already; the moving line under the top bar shows that its numbers are being read.
        var busy = BeginBusy();
        var (loaded, error) = await Runner.ReadAsync(async sp =>
        {
            var summary = await sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync();
            var link = await sp.GetRequiredService<DeviceCloudLinkHandler>().GetStatusAsync();
            return (summary, link);
        });
        ErrorMessage = error;
        if (loaded.summary is not null)
        {
            BusinessName = loaded.summary.BusinessName;
            BranchName = loaded.summary.BranchName;
            PendingOutboxCount = loaded.summary.PendingOutboxCount;
        }

        var (plan, _) = await Runner.ReadAsync(sp => sp.GetRequiredService<UniversalPOS.Application.Licensing.LicenceStatusHandler>().GetAsync());
        PlanNotice = plan?.Notice ?? string.Empty;
        PlanNoticeTitle = plan?.NoticeTitle;

        ShiftSummary = string.Empty;
        MissedZ = null;
        if (CanSell)
        {
            var (shift, _) = await Runner.ReadAsync(sp => sp.GetRequiredService<UniversalPOS.Application.Cash.ShiftHandler>().GetStatusAsync());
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
            var (utang, _) = await Runner.ReadAsync(sp => sp.GetRequiredService<UniversalPOS.Application.Customers.CustomerHandler>().SummaryAsync(3));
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
        HasKpis = false;
        TopProducts.Clear();
        UniversalPOS.Application.Reports.DashboardView? today = null;
        if (CanViewReports)
        {
            (today, _) = await Runner.ReadAsync(async sp =>
            {
                var reports = sp.GetRequiredService<UniversalPOS.Application.Reports.ReportsHandler>();
                var (from, to) = await reports.ResolveAsync(UniversalPOS.Application.Reports.ReportPeriod.Today);
                return await reports.DashboardAsync(from, to);
            });
        }

        if (today is not null)
        {
            HasKpis = true;
            KpiSales = Numbers.Money(today.SalesWithVat);
            KpiSalesNote = today.SalesCount == 1 ? "1 sale today" : $"{today.SalesCount} sales today";
            KpiProfit = today.GrossProfit is { } profit ? Numbers.Money(profit) : "Hidden";
            KpiProfitNote = today.GrossMarginPercent is { } margin ? $"{margin:0.#}% margin" : "Owner and admin only";
            KpiUtang = Numbers.Money(today.Receivables);
            KpiUtangNote = "Customers owe";
            KpiStock = (today.LowStock + today.OutOfStock).ToString(System.Globalization.CultureInfo.CurrentCulture);
            KpiStockNote = $"{today.LowStock} low · {today.OutOfStock} out";
            var rank = 0;
            foreach (var top in today.TopProducts.Take(5))
            {
                TopProducts.Add(new HomeTopProduct(++rank, top.Name, Numbers.Quantity(top.Quantity) + " sold", Numbers.Money(top.Sales)));
            }

            if (CanSeeProfit)
            {
                TodayTile = $"Today: sales {Numbers.Money(today.SalesWithVat)} ({today.SalesCount}) · gross profit {Numbers.Money(today.GrossProfit ?? 0m)}"
                            + $" · expenses {Numbers.Money(today.Expenses)}";
            }
        }

        HasTopProducts = TopProducts.Count > 0;
        busy.Dispose(); // the check of the internet below may take long without internet; nobody waits for it

        CloudWarning = loaded.link switch
        {
            { RevokedAt: not null } link => CloudAccountViewModel.RefusedText(link),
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

        var (wallets, _) = await Runner.ReadAsync(async sp =>
            await sp.GetRequiredService<UniversalPOS.Application.EServices.ServiceHandler>().ListWalletsAsync());
        var lowWallets = wallets?.Where(w => w.IsLow).ToList() ?? [];

        // The daily automatic backup runs in the background when it is due (docs/SPRINT-09.md).
        _ = _autoBackup.RunIfDueAsync();
        var (backup, _) = await Runner.ReadAsync(sp => sp.GetRequiredService<UniversalPOS.Application.Backup.BackupHandler>().GetStatusAsync());

        var incoming = 0;
        UniversalPOS.Application.Inventory.ExpiryList? expiring = null;
        CanTransfer = false;
        if (CanViewStock)
        {
            (var transfers, _) = await Runner.ReadAsync(async sp =>
            {
                var queries = sp.GetRequiredService<UniversalPOS.Application.Inventory.StockTransferQueries>();
                return new TransferNotice((await queries.OtherStoresAsync()).Count > 0, await queries.ToReceiveAsync());
            });
            CanTransfer = transfers?.HasOtherStores == true;
            incoming = transfers?.ToReceive ?? 0;
            (expiring, _) = await Runner.ReadAsync(sp => sp.GetRequiredService<UniversalPOS.Application.Inventory.ExpiryHandler>().SoonAsync());
        }

        Attention.Clear();
        if (backup?.MovedAt is { } movedAt)
        {
            Attention.Add(HomeAttention.Error("Data moved to another device",
                $"Moved on {movedAt.ToLocalTime():MMM d, yyyy}. This device is read-only: view and export records only.", Routes.Backup));
        }
        else if (CanBackup && backup is { AutomaticEnabled: false } && (backup.LastBackupAt is not { } lastBackup || DateTimeOffset.UtcNow - lastBackup > TimeSpan.FromDays(7)))
        {
            Attention.Add(HomeAttention.Warning("No recent backup",
                backup.LastBackupAt is { } at ? $"Last backup {at.ToLocalTime():MMM d}. Turn on the automatic daily backup." : "Save a backup file or turn on the automatic daily backup.",
                Routes.Backup));
        }

        if (CloudWarning is not null)
        {
            Attention.Add(HomeAttention.Error("Cloud account", CloudWarning, Routes.CloudAccount));
        }

        if (MissedZ is not null)
        {
            Attention.Add(HomeAttention.Error("Z-reading missing", MissedZ, Routes.Readings));
        }

        if (incoming > 0)
        {
            Attention.Add(HomeAttention.Info("On the way to you",
                incoming == 1 ? "1 transfer from another branch. Count it when it arrives." : $"{incoming} transfers from other branches. Count them when they arrive.",
                Routes.Transfers));
        }

        if (today is { OutOfStock: > 0 })
        {
            Attention.Add(HomeAttention.Error("Out of stock", $"{today.OutOfStock} products have none left", Routes.Stock));
        }

        if (today is { LowStock: > 0 })
        {
            Attention.Add(HomeAttention.Warning("Low stock", $"{today.LowStock} products are at or below their reorder level", Routes.Stock));
        }

        if (expiring is { Expired: > 0 })
        {
            Attention.Add(HomeAttention.Error("Expired goods", (expiring.Expired == 1 ? "1 item" : $"{expiring.Expired} items")
                + " may still be on the shelf. In Stock, show Expiring soon and take them out.", Routes.Stock));
        }

        if (expiring is { Soon: > 0 })
        {
            Attention.Add(HomeAttention.Warning("Expiring soon", (expiring.Soon == 1 ? "1 item expires" : $"{expiring.Soon} items expire")
                + $" in the next {expiring.WarnDays} days. In Stock, show Expiring soon.", Routes.Stock));
        }

        if (today is { PayablesOverdue: > 0 } && CanViewSuppliers)
        {
            Attention.Add(HomeAttention.Warning("Supplier bills overdue", Numbers.Money(today.PayablesOverdue) + " past due", Routes.Suppliers));
        }

        if (lowWallets.Count > 0)
        {
            Attention.Add(HomeAttention.Warning("Low wallet balance",
                string.Join(" · ", lowWallets.Select(w => $"{w.Name} {Numbers.Money(w.Balance)}")) + ". Top up before the next cash-in or load.",
                Routes.ServiceWallets));
        }

                if (CanSell && ShiftSummary.StartsWith("No shift", StringComparison.Ordinal))
        {
            Attention.Add(HomeAttention.Info("No shift open", "Open a shift in Cash drawer before selling", Routes.CashDrawer));
        }

        if (PendingOutboxCount > 0 && !IsApiReachable)
        {
            Attention.Add(HomeAttention.Info("Waiting to upload", $"{PendingOutboxCount} changes are saved on this device", null));
        }

        if (Attention.Count == 0)
        {
            Attention.Add(HomeAttention.Good("All good", "Nothing needs your attention right now", null));
        }
    }

    /// <summary>Home shows the businesses when there are several, each with its own screen and Sell button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBusinesses))]
    public partial IReadOnlyList<BusinessHub> Businesses { get; set; } = [];

    public bool HasBusinesses => Businesses.Count > 1;

    /// <summary>One "Start selling" only when there is one thing to sell with.</summary>
    [ObservableProperty]
    public partial bool CanStartSelling { get; set; }

    private void ShowBusinesses()
    {
        var businesses = AppChrome.Current?.Businesses ?? [];
        if (!businesses.SequenceEqual(Businesses))
        {
            Businesses = businesses;
        }

        CanStartSelling = CanSell && !HasBusinesses;
    }

    /// <summary>The Settings screen: set-up only. Daily work is in the menu and in each business.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TileSection> Settings { get; set; } = [];

    private IReadOnlyList<TileSection> SettingSections() => TileSection.From(
        ("Products for the whole business",
        [
            CanChooseModules ? new Tile(Icons.Sell, "What does this branch sell?", "Turn a service on or off.", Routes.StoreModules) : null,
            CanManageCatalog ? new Tile(Icons.Products, "Categories, brands and units", "The lists used when adding a product.", Routes.CatalogSetup) : null,
            CanManageCatalog ? new Tile(Icons.Products, "Import or export products", "Add or change many products from a file (CSV).", Routes.CatalogCsv) : null,
            new Tile(Icons.Scan, "Price check", "Scan an item to see its price and stock.", Routes.PriceCheck),
        ]),
        ("People and security",
        [
            CanManageUsers ? new Tile(Icons.Staff, "Users", "Add staff, set PINs and choose their branches.", Routes.Users) : null,
            CanOnlyUnlockUsers ? new Tile(Icons.Lock, "Unlock users", "For someone who typed a wrong PIN too often.", Routes.LockedUsers) : null,
            CanManageRoles ? new Tile(Icons.Approve, "Roles and permissions", "What a cashier, manager or owner may do.", Routes.Roles) : null,
            CanEditSettings ? new Tile(Icons.Settings, "Security settings", "Auto-lock, wrong PIN limit and approvals.", Routes.SecuritySettings) : null,
            new Tile(Icons.Approve, "PIN, password and fingerprint", "Only for your own sign-in.", Routes.ChangeCredentials),
            CanViewAudit ? new Tile(Icons.Readings, "Audit log", "Who did what, and when.", Routes.AuditLog) : null,
        ]),
        ("Receipts and BIR",
        [
            CanEditSettings ? new Tile(Icons.Print, "Receipt printer", "Choose the printer and paper width.", Routes.PrinterSettings) : null,
            CanEditSettings ? new Tile(Icons.Discount, "BIR registration and SC/PWD discounts", "TIN, permit details and discount rules.", Routes.BirRegistration) : null,
            new Tile(Icons.Receipt, "BIR records", "E-journal, totals and the discount register.", Routes.Records),
            CanViewBirReports ? new Tile(Icons.Reports, "BIR reports and monthly sales export", "The reports the BIR asks for.", Routes.Reports,
                new Dictionary<string, object> { [Routes.TypeParameter] = ReportsViewModel.BirMode }) : null,
        ]),
        ("Branch, backup and cloud",
        [
            CanManageBusiness ? new Tile(Icons.Home, "Business and branches", "Names and addresses.", Routes.Business) : null,
            CanBackup ? new Tile(Icons.Backup, "Backup, restore and move", "Save a copy, or move to another device.", Routes.Backup) : null,
            CanLinkAccount ? new Tile(Icons.Online, "Cloud account", "Link this branch to your account.", Routes.CloudAccount) : null,
            IsOwner ? new Tile(Icons.Refund, "Transfer or reset this device", "Use it in another branch or account, or start as new.", Routes.DeviceTransfer) : null,
            new Tile(Icons.Sync, "Sync with the cloud", "What is waiting to upload, and the last sync.", Routes.Sync),
            CanEditSettings ? new Tile(Icons.Stock, "Last-piece check", "Stop two counters from selling the same last piece.", Routes.LastPiece) : null,
        ]));

    [RelayCommand]
    private Task OpenAttentionAsync(HomeAttention item) =>
        item.Route is { } route ? OpenAsync(route) : Task.CompletedTask;

    /// <summary>A new business is asked "What does this store sell?" once, on its first Home.</summary>
    public Task AskWhatIsSoldAsync()
    {
        if (!StoreModulesViewModel.AskOnce || !CanChooseModules)
        {
            return Task.CompletedTask;
        }

        StoreModulesViewModel.AskOnce = false;
        return _navigator.GoToAsync(Routes.StoreModules);
    }

    [RelayCommand]
    private Task StartSellingAsync() => OpenAsync("sell");

    [RelayCommand]
    private Task OpenTileAsync(Tile tile) => OpenAsync(tile.Route, tile.Parameters);

    [RelayCommand]
    private Task GoAsync(string route) => OpenAsync(route);

    /// <summary>Menu screens open the way the menu opens them, so the right service is lit and has its tools.</summary>
    private Task OpenAsync(string route, IDictionary<string, object>? parameters = null) =>
        AppChrome.Current is { } chrome ? chrome.OpenAsync(route, parameters) : _navigator.GoToAsync(route, parameters);

    /// <summary>"Sell" on a service's card.</summary>
    [RelayCommand]
    private Task SellInAsync(BusinessHub hub) =>
        AppChrome.Current is { } chrome ? chrome.OpenSellAsync(chrome.SellChoices.FirstOrDefault(c => c.Key == hub.Menu.Key)) : Task.CompletedTask;

    [RelayCommand]
    private Task ReceiveAsync() => OpenAsync(Routes.StockDocument, new Dictionary<string, object> { [Routes.TypeParameter] = StockDocumentType.Delivery });

    /// <summary>The session screens show the lock screen when the session locks.</summary>
    [RelayCommand]
    private Task LockAsync() => Runner.RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().LockAsync());
}

/// <summary>One row of Home's "Top products today".</summary>
public sealed record HomeTopProduct(int Rank, string Name, string QuantityText, string SalesText);

/// <summary>One row of Home's "Needs attention": colour always comes with an icon and text.</summary>
/// <summary>Whether transfers apply to this business, and how many are coming to this store.</summary>
public sealed record TransferNotice(bool HasOtherStores, int ToReceive);

public sealed record HomeAttention(string Icon, Color Soft, string Title, string Detail, string? Route)
{
    public bool HasRoute => Route is not null;

    public static HomeAttention Error(string title, string detail, string? route) =>
        new(Resources.Styles.Icons.Warning, Color.FromArgb("#FEE4E2"), title, detail, route);

    public static HomeAttention Warning(string title, string detail, string? route) =>
        new(Resources.Styles.Icons.Warning, Color.FromArgb("#FEF0C7"), title, detail, route);

    public static HomeAttention Info(string title, string detail, string? route) =>
        new(Resources.Styles.Symbols.Info, Color.FromArgb("#D1E9FF"), title, detail, route);

    public static HomeAttention Good(string title, string detail, string? route) =>
        new(Resources.Styles.Icons.Success, Color.FromArgb("#D1FADF"), title, detail, route);
}
