using Android.App;
using Android.Content.PM;
using Android.Views;
using UniversalPOS.App.Services;

namespace UniversalPOS.App;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.Portrait,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density |
                           ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public class MainActivity : MauiAppCompatActivity
{
    private InactivityMonitor? _inactivity;

    // Every touch or key press (including the scan button) resets the auto-lock timer.
    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        Inactivity?.Touch();
        return base.DispatchTouchEvent(e);
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        Inactivity?.Touch();
        return base.DispatchKeyEvent(e);
    }

    private InactivityMonitor? Inactivity =>
        _inactivity ??= IPlatformApplication.Current?.Services.GetService(typeof(InactivityMonitor)) as InactivityMonitor;
}
