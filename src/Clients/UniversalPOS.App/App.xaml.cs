using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App;

public partial class App : Microsoft.Maui.Controls.Application
{
    private readonly AppShell _shell;
    private readonly SessionScreens _sessionScreens;
    private readonly InactivityMonitor _inactivity;

    public App(AppShell shell, SessionScreens sessionScreens, InactivityMonitor inactivity, AppChrome chrome)
    {
        InitializeComponent();
        // Always light: easier to read in a bright store (owner's choice, Sprint 08c). The frame state must exist
        // before the first screen uses the "AppChrome" template.
        UserAppTheme = AppTheme.Light;
        _ = chrome;
        _shell = shell;
        _sessionScreens = sessionScreens;
        _inactivity = inactivity;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        _sessionScreens.Attach();
        _inactivity.Start(Dispatcher);

        var window = new Window(_shell) { Title = AppChrome.ProductName };

        // Coming back from the background: lock at once if the idle time has passed.
        window.Resumed += async (_, _) => await _inactivity.CheckAsync();
        window.Activated += async (_, _) => await _inactivity.CheckAsync();
        return window;
    }
}
