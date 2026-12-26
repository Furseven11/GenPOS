using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using AndroidX.Core.View;
using View = Android.Views.View;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// Makes the system's splash screen and the loading page (StartupPage) look like one screen. Android removes the splash screen at
/// the app's first frame, which used to be plain blue because the page's logo was still loading. Frames are now held back until
/// that logo is ready, in the same place and size. The status and navigation bars stay blue until the loading page is left.
/// </summary>
internal static class StartupScreen
{
    /// <summary>Never hold the splash screen longer than this, whatever goes wrong with the logo.</summary>
    private const long LongestHoldMs = 3000;

    private static VisualElement? _group;
    private static Microsoft.Maui.Controls.Image? _logo;
    private static Action? _splashGone;
    private static bool _splashHasGone;
    private static bool _left;
    private static bool? _navigationIconsWereDark;

    /// <summary>
    /// How large (dp) the splash screen draws Resources/Splash/splash.svg. Android 12 and later draw it at 192 (measured on the
    /// owner's phone: the logo is 78 dp wide); before that MAUI's own splash picture is shown at its BaseSize of 288.
    /// </summary>
    public static double SplashSize => OperatingSystem.IsAndroidVersionAtLeast(31) ? 192 : 288;

    /// <summary>The loading page is made: hold the splash screen until <paramref name="logo"/> can be drawn.</summary>
    public static void TakeOver(VisualElement group, Microsoft.Maui.Controls.Image logo, Action splashGone)
    {
        _group = group;
        _logo = logo;
        _splashGone = splashGone;
        if (_splashHasGone)
        {
            logo.Dispatcher.Dispatch(ReportSplashGone); // the page came later than the longest hold
        }
    }

    /// <summary>The loading page is left: the other screens are light, so the bars get their normal look back.</summary>
    public static void Leave()
    {
        _left = true;
        _group = null;
        _logo = null;
        _splashGone = null;
        if (Platform.CurrentActivity is { } activity)
        {
            ApplySystemBars(activity);
        }
    }

    public static void HoldSplash(Activity activity)
    {
        // A new window while the app is already past its loading page has nothing to wait for.
        if (!_left && activity.FindViewById(Android.Resource.Id.Content) is { ViewTreeObserver: { } observer } content)
        {
            observer.AddOnPreDrawListener(new Hold(content));
        }
    }

    public static void ApplySystemBars(Activity activity)
    {
        if (activity.Window is not { } window || WindowCompat.GetInsetsController(window, window.DecorView) is not { } insets)
        {
            return;
        }

        insets.AppearanceLightStatusBars = _left;
        if (!_left)
        {
            _navigationIconsWereDark ??= insets.AppearanceLightNavigationBars;
            insets.AppearanceLightNavigationBars = false;
        }
        else if (_navigationIconsWereDark is { } dark)
        {
            insets.AppearanceLightNavigationBars = dark;
            _navigationIconsWereDark = null;
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            window.NavigationBarContrastEnforced = _left; // Android's pale strip behind the three buttons
        }
    }

    private static void ReportSplashGone()
    {
        var gone = _splashGone;
        _splashGone = null;
        gone?.Invoke();
    }

    private static bool LogoReady() => _logo?.Handler?.PlatformView is ImageView { Drawable: not null, Width: > 0 };

    /// <summary>The splash screen centres its logo in the whole window; do the same wherever the page itself starts and ends.</summary>
    private static void CentreInWindow()
    {
        if (_group?.Handler?.PlatformView is not View { RootView: { } root, Resources.DisplayMetrics: { } metrics } view)
        {
            return;
        }

        var place = new int[2];
        view.GetLocationInWindow(place);
        var off = (root.Height / 2.0) - (place[1] + (view.Height / 2.0));
        _group.TranslationY += off / metrics.Density;
    }

    private sealed class Hold(View content) : Java.Lang.Object, ViewTreeObserver.IOnPreDrawListener
    {
        private long _since;
        private bool _done;

        public bool OnPreDraw()
        {
            if (_done)
            {
                return true;
            }

            var now = SystemClock.ElapsedRealtime();
            _since = _since == 0 ? now : _since;
            if (!_left && !LogoReady() && now - _since < LongestHoldMs)
            {
                return false;
            }

            _done = true;
            CentreInWindow();
            if (content.ViewTreeObserver is { IsAlive: true } observer)
            {
                observer.RemoveOnPreDrawListener(this);
            }

            _splashHasGone = true;
            content.Post(ReportSplashGone); // after this frame, so the page is first seen exactly as the splash screen was
            return true;
        }
    }
}
