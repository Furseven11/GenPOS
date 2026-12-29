namespace UniversalPOS.App.Controls;

/// <summary>
/// A text box without its own line or background, for use inside a rounded box that shows the focus instead.
/// The app-wide Entry style does not apply to it.
/// </summary>
public sealed class PillEntry : Entry
{
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
#if ANDROID
        if (Handler?.PlatformView is Android.Widget.EditText box)
        {
            box.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
        }
#elif WINDOWS
        if (Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox box)
        {
            var none = new Microsoft.UI.Xaml.Thickness(0);
            box.BorderThickness = none;
            box.Resources["TextControlBorderThemeThickness"] = none;
            box.Resources["TextControlBorderThemeThicknessFocused"] = none;
        }
#endif
    }
}
