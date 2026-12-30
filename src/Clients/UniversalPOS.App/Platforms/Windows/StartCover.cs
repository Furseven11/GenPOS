using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using UniversalPOS.App.ViewModels;
using Native = Microsoft.UI.Xaml.Controls;
using NativeBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using NativeColor = Windows.UI.Color;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// The loading screen from the window's first moment. Windows shows the window before MAUI has made its first page, and until then it was
/// plain white: 2 to 3 seconds at a first start, longer on a slow PC or right after an update (docs/SPRINT-46.md). This cover is plain WinUI,
/// so it is drawn with the first frame, and Windows keeps its bar moving while the app is still busy. StartupPage looks the same and takes over.
/// </summary>
internal static class StartCover
{
    /// <summary>Whatever goes wrong, what is under the cover must come into view.</summary>
    private static readonly TimeSpan LongestShown = TimeSpan.FromSeconds(60);

    /// <summary>The strip with the window's name and buttons stays free.</summary>
    private const double TitleStrip = 32;

    private static Native.Panel? s_root;
    private static Native.Grid? s_cover;
    private static bool s_used;

    /// <summary>When the window is made, before it is shown.</summary>
    public static void Put(Microsoft.UI.Xaml.Window window)
    {
        if (s_used || window.Content is not Native.Panel root)
        {
            return;
        }

        s_used = true;
        var white = new NativeBrush(NativeColor.FromArgb(255, 255, 255, 255));
        var working = new Native.StackPanel
        {
            Spacing = 12,
            Width = 320,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
            RenderTransform = new TranslateTransform { Y = Pages.StartupPage.WorkingBelowMiddle },
        };
        working.Children.Add(new Native.ProgressBar { IsIndeterminate = true, Width = 240, Foreground = white });
        working.Children.Add(new Native.TextBlock
        {
            Text = StartupViewModel.Opening,
            FontSize = 15,
            Foreground = white,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
        });

        s_cover = new Native.Grid
        {
            Background = new NativeBrush(NativeColor.FromArgb(255, 0x15, 0x5E, 0xEF)),
            Margin = new Microsoft.UI.Xaml.Thickness(0, TitleStrip, 0, 0),
        };
        s_cover.Children.Add(new Native.Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///startup_logo.png")),
            Width = Pages.StartupPage.FinishedLogoSize,
            Height = Pages.StartupPage.FinishedLogoSize,
        });
        s_cover.Children.Add(working);
        s_root = root;
        root.Children.Add(s_cover);

        var limit = window.DispatcherQueue.CreateTimer();
        limit.Interval = LongestShown;
        limit.IsRepeating = false;
        limit.Tick += (_, _) => TakeAway();
        limit.Start();
    }

    /// <summary>The page under it is drawn.</summary>
    public static void TakeAway()
    {
        if (s_cover is not null)
        {
            s_root?.Children.Remove(s_cover);
        }

        s_cover = null;
        s_root = null;
    }
}
