using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.Services.Updates;
using UniversalPOS.Infrastructure.SelfOrdering;

namespace UniversalPOS.App;

public partial class App : Microsoft.Maui.Controls.Application
{
    private readonly AppShell _shell;
    private readonly SessionScreens _sessionScreens;
    private readonly InactivityMonitor _inactivity;
    private readonly UpdateCenter _updates;
    private readonly Services.Sync.SyncCenter _sync;

    public App(AppShell shell, SessionScreens sessionScreens, InactivityMonitor inactivity, AppChrome chrome, UpdateCenter updates,
        Services.Sync.SyncCenter sync, SelfOrderServer selfOrdering,
        UniversalPOS.Infrastructure.StoreOrders.StoreOrderConnection storeOrders)
    {
        InitializeComponent();
        // Always light: easier to read in a bright store (owner's choice, Sprint 08c). The frame state must exist
        // before the first screen uses the "AppChrome" template.
        UserAppTheme = AppTheme.Light;
        _ = chrome;
        _shell = shell;
        _sessionScreens = sessionScreens;
        _inactivity = inactivity;
        _updates = updates;
        _sync = sync;

        // A till that sleeps can't answer its kiosks, so its screen stays on while self-ordering is on.
        void KeepAwake(object? sender, EventArgs e) =>
            MainThread.BeginInvokeOnMainThread(() => DeviceDisplay.Current.KeepScreenOn = selfOrdering.IsRunning || storeOrders.IsRunning);
        selfOrdering.StateChanged += KeepAwake;
        storeOrders.StateChanged += KeepAwake; // a sleeping counter can't answer customers
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        _sessionScreens.Attach();
        _inactivity.Start(Dispatcher);
        _updates.Start(Dispatcher);
        _sync.Start(Dispatcher);

        var window = new Window(_shell) { Title = AppChrome.ProductName };

        // Coming back from the background: lock at once if the idle time has passed.
        window.Resumed += async (_, _) => await _inactivity.CheckAsync();
        window.Activated += async (_, _) => await _inactivity.CheckAsync();
        return window;
    }
}
