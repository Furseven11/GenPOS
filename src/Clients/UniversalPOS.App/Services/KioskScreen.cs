namespace UniversalPOS.App.Services;

/// <summary>
/// Keeps customers on the ordering page while this device is a kiosk. Android pins the screen (it asks the staff once, when the kiosk
/// starts) and hides its bars; Windows fills the screen, but a keyboard can still leave it (docs/SPRINT-19.md §5).
/// </summary>
internal static class KioskScreen
{
    public static void Enter()
    {
        DeviceDisplay.Current.KeepScreenOn = true;
#if ANDROID
        if (Platform.CurrentActivity is { } activity)
        {
            ShowBars(activity, show: false);
            if (activity.GetSystemService(Android.Content.Context.ActivityService) is Android.App.ActivityManager { LockTaskModeState: Android.App.LockTaskMode.None })
            {
                activity.StartLockTask();
            }
        }
#elif WINDOWS
        SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
#endif
    }

    public static void Leave()
    {
        DeviceDisplay.Current.KeepScreenOn = false;
#if ANDROID
        if (Platform.CurrentActivity is { } activity)
        {
            if (activity.GetSystemService(Android.Content.Context.ActivityService) is Android.App.ActivityManager { LockTaskModeState: not Android.App.LockTaskMode.None })
            {
                activity.StopLockTask();
            }

            ShowBars(activity, show: true);
        }
#elif WINDOWS
        SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
#endif
    }

    /// <summary>Before the first web view is made.</summary>
    public static void Prepare()
    {
#if WINDOWS
        // The web view keeps its working files beside the program unless told otherwise.
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(FileSystem.CacheDirectory, "webview"));
#endif
    }

#if ANDROID
    private static void ShowBars(Android.App.Activity activity, bool show)
    {
        if (activity.Window is not { } window || AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView) is not { } bars)
        {
            return;
        }

        var all = AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars();
        if (show)
        {
            bars.Show(all);
        }
        else
        {
            bars.SystemBarsBehavior = AndroidX.Core.View.WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
            bars.Hide(all);
        }
    }
#elif WINDOWS
    private static void SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind kind)
    {
        if (Microsoft.Maui.Controls.Application.Current?.Windows is [{ Handler.PlatformView: Microsoft.UI.Xaml.Window window }, ..])
        {
            window.AppWindow.SetPresenter(kind);
        }
    }
#endif
}
