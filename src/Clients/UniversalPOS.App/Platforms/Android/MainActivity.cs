using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using UniversalPOS.App.Platforms;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;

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

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // The app has one, light look. Some phones darken apps by themselves in dark mode, which made typed text hard to read.
        if (OperatingSystem.IsAndroidVersionAtLeast(29) && Window?.DecorView is { } screen)
        {
            screen.ForceDarkAllowed = false;
        }

        NoAutofill.Keep(Window?.DecorView);
        StartupScreen.HoldSplash(this);
    }

    // The screens are light up to the top edge, so the clock, battery and signal icons must be dark to be seen;
    // only the blue loading page needs white ones.
    protected override void OnResume()
    {
        base.OnResume();
        StartupScreen.ApplySystemBars(this);
    }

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
