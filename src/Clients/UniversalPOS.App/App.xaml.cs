using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App;

public partial class App : Microsoft.Maui.Controls.Application
{
    private readonly AppShell _shell;
    private readonly SessionScreens _sessionScreens;
    private readonly InactivityMonitor _inactivity;

    public App(AppShell shell, SessionScreens sessionScreens, InactivityMonitor inactivity)
    {
        InitializeComponent();
        _shell = shell;
        _sessionScreens = sessionScreens;
        _inactivity = inactivity;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        _sessionScreens.Attach();
        _inactivity.Start(Dispatcher);

        var window = new Window(_shell) { Title = "UniversalPOS" };

        // Coming back from the background: lock at once if the idle time has passed.
        window.Resumed += async (_, _) => await _inactivity.CheckAsync();
        window.Activated += async (_, _) => await _inactivity.CheckAsync();
        return window;
    }
}
