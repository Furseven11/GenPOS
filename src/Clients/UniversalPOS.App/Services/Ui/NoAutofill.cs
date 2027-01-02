#if ANDROID
using Android.Views;
using Microsoft.Maui.Handlers;
#endif

namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// Keeps Google Password Manager (or another autofill app) away from every box of the app. Android guesses which boxes are a user
/// name and a password, and offered a saved password on ordinary forms such as Add product. The counter is shared by its staff, so
/// a password the phone fills in by itself is not wanted on the sign-in screen either: they use their PIN or fingerprint.
/// </summary>
public static class NoAutofill
{
    /// <summary>Box by box as well as for the whole window, because a pop-up page has a window of its own.</summary>
    public static void ForAllBoxes()
    {
#if ANDROID
        EntryHandler.Mapper.AppendToMapping(nameof(NoAutofill), static (handler, _) => Keep(handler.PlatformView));
        EditorHandler.Mapper.AppendToMapping(nameof(NoAutofill), static (handler, _) => Keep(handler.PlatformView));
        SearchBarHandler.Mapper.AppendToMapping(nameof(NoAutofill), static (handler, _) => Keep(handler.PlatformView));
#endif
    }

#if ANDROID
    /// <summary>This view and everything inside it. Android 8 and later; before that there is no autofill.</summary>
    public static void Keep(Android.Views.View? view)
    {
        if (view is not null && OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            view.ImportantForAutofill = ImportantForAutofill.NoExcludeDescendants;
        }
    }
#endif
}
