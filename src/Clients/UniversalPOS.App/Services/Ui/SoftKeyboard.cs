#if ANDROID
using Microsoft.Maui.Handlers;
#endif

namespace UniversalPOS.App.Services.Ui;

/// <summary>Android leaves the keyboard open when the next thing tapped is not a text box, so a list to choose from opens over it.</summary>
public static class SoftKeyboard
{
    public static void Close()
    {
#if ANDROID
        if (Platform.CurrentActivity is { CurrentFocus.WindowToken: { } token } activity)
        {
            (activity.GetSystemService(Android.Content.Context.InputMethodService) as Android.Views.InputMethods.InputMethodManager)?.HideSoftInputFromWindow(token, 0);
        }
#endif
    }

    /// <summary>The other choices (unit, tax, supplier...) keep Android's own short list; the keyboard closes for them too.</summary>
    public static void CloseForPickers()
    {
#if ANDROID
        PickerHandler.Mapper.AppendToMapping("CloseSoftKeyboard", static (handler, _) =>
        {
            handler.PlatformView.Click -= OnPickerClicked;
            handler.PlatformView.Click += OnPickerClicked;
        });
#endif
    }

#if ANDROID
    private static void OnPickerClicked(object? sender, EventArgs e) => Close();
#endif
}
