using UniversalPOS.App.Services;

namespace UniversalPOS.App.WinUI;

public partial class App : MauiWinUIApplication
{
    public App()
    {
        SingleInstance.EnsureOrExit();
        StartupCrashLog.HookUnhandledExceptions();
        UnhandledException += (_, e) => StartupCrashLog.Write("WinUI.UnhandledException", e.Exception);
        InitializeComponent();
    }

    protected override MauiApp CreateMauiApp()
    {
        try
        {
            return MauiProgram.CreateMauiApp();
        }
        catch (Exception ex)
        {
            StartupCrashLog.Write("CreateMauiApp", ex);
            throw;
        }
    }
}
