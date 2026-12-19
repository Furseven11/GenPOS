namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// Short, shared animations (fades and small slides) that respect the device's "remove animations" setting.
/// Kept brief on purpose: a cashier should never wait for an animation.
/// </summary>
public static class Motion
{
    /// <summary>Length of a screen fade (sign-in to Home).</summary>
    public const uint ScreenMs = 200;

    /// <summary>Length of a toast sliding in or out.</summary>
    public const uint ToastMs = 160;

    /// <summary>
    /// False when the user turned animations off (Android: Developer/Accessibility "Remove animations", which sets the
    /// animator scale to 0; Windows: Settings › Accessibility › Visual effects › Animation effects off).
    /// </summary>
    public static bool Enabled
    {
        get
        {
            try
            {
#if ANDROID
                var resolver = Platform.AppContext.ContentResolver;
                return resolver is null
                       || Android.Provider.Settings.Global.GetFloat(resolver, Android.Provider.Settings.Global.AnimatorDurationScale, 1f) > 0f;
#elif WINDOWS
                return new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
#else
                return true;
#endif
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                return true;
            }
        }
    }

    /// <summary>Fades a view in, rising a few pixels. Without animations it just appears.</summary>
    public static async Task EnterAsync(VisualElement view, uint length = ScreenMs)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (!Enabled)
        {
            view.Opacity = 1;
            view.TranslationY = 0;
            return;
        }

        view.Opacity = 0;
        view.TranslationY = 8;
        await Task.WhenAll(
            view.FadeToAsync(1, length, Easing.CubicOut),
            view.TranslateToAsync(0, 0, length, Easing.CubicOut));
    }

    /// <summary>Fades a view out. Without animations it returns at once.</summary>
    public static async Task LeaveAsync(VisualElement view, uint length = ScreenMs)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (!Enabled)
        {
            return;
        }

        await view.FadeToAsync(0, length, Easing.CubicIn);
    }
}
