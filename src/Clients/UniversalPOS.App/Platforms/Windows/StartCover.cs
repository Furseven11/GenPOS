using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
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
/// plain white: 2 to 3 seconds at a first start, longer on a slow PC or right after an update (docs/SPRINT-46.md).
/// The steps: the window stays out of sight until this small cover is drawn in it; the cover is all it has at first, because MAUI's own content
/// would hold up the first picture; then that content comes in under the cover, and StartupPage, which looks the same, takes over.
/// </summary>
internal static class StartCover
{
    /// <summary>Whatever goes wrong, what is under the cover must come into view.</summary>
    private static readonly TimeSpan LongestShown = TimeSpan.FromSeconds(60);

    /// <summary>The strip with the window's name and buttons stays free.</summary>
    private const double TitleStrip = 32;

    /// <summary>The window comes into sight by then, also when the logo can't be read.</summary>
    private static readonly TimeSpan LongestHidden = TimeSpan.FromSeconds(1.5);

    private static Action? s_contentIsBack;
    private static Microsoft.UI.Xaml.Window? s_window;
    private static int s_frames;
    private static bool s_logoRead;
    private static bool s_inSight;
    private static Native.Panel? s_root;
    private static Native.Grid? s_cover;
    private static bool s_used;

    /// <summary>When the window is made, before it is shown.</summary>
    /// <param name="contentIsBack">Called when the window has its own content again.</param>
    public static void Put(Microsoft.UI.Xaml.Window window, Action contentIsBack)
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
        var picture = new BitmapImage();
        picture.ImageOpened += (_, _) => s_logoRead = true;
        picture.ImageFailed += (_, _) => s_logoRead = true;
        picture.UriSource = new Uri("ms-appx:///startup_logo.png");
        s_cover.Children.Add(new Native.Image
        {
            Source = picture,
            Width = Pages.StartupPage.FinishedLogoSize,
            Height = Pages.StartupPage.FinishedLogoSize,
        });
        s_cover.Children.Add(working);
        s_root = root;
        s_window = window;
        s_contentIsBack = contentIsBack;
        Hide(window, true);
        window.Content = s_cover;
        CompositionTarget.Rendering += OnDrawn;
        After(window, LongestHidden, () =>
        {
            Show();
            BringContentBack();
        });
        After(window, LongestShown, TakeAway);
    }

    /// <summary>True while the window has only the cover, so nothing should be tied to its content yet.</summary>
    public static bool IsAlone => s_window is not null;

    private static void After(Microsoft.UI.Xaml.Window window, TimeSpan time, Action action)
    {
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = time;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => action();
        timer.Start();
    }

    private static void OnDrawn(object? sender, object e)
    {
        if (!s_logoRead || ++s_frames < 3)
        {
            return;
        }

        if (!s_inSight)
        {
            Show();
        }
        else if (s_frames >= 6)
        {
            // Not inside the drawing of a frame.
            CompositionTarget.Rendering -= OnDrawn;
            s_window?.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, BringContentBack);
        }
    }

    private static void Show()
    {
        if (!s_inSight && s_window is { } window)
        {
            s_inSight = true;
            Hide(window, false);
        }
    }

    private static void BringContentBack()
    {
        CompositionTarget.Rendering -= OnDrawn;
        if (s_window is not { } window || s_root is null || s_cover is null)
        {
            return;
        }

        s_window = null;
        window.Content = s_root;
        s_root.Children.Add(s_cover);
        s_contentIsBack?.Invoke();
        s_contentIsBack = null;
    }

    /// <summary>Out of sight for the person only: Windows still draws the window. When it doesn't work, the window is simply seen earlier.</summary>
    private static void Hide(Microsoft.UI.Xaml.Window window, bool hidden)
    {
        const int cloak = 13;
        var value = hidden ? 1 : 0;
        _ = DwmSetWindowAttribute(WinRT.Interop.WindowNative.GetWindowHandle(window), cloak, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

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
