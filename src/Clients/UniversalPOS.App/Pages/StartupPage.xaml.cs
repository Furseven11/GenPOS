using SkiaSharp.Extended.UI.Controls;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
#if ANDROID
using UniversalPOS.App.Platforms;
#endif

namespace UniversalPOS.App.Pages;

public partial class StartupPage : ContentPage
{
    private readonly StartupViewModel _viewModel;
    /// <summary>The size at which StartLogo's logo is as large as the one in the 280-wide finished animation.</summary>
    internal const double FinishedLogoSize = 357;

    /// <summary>The bar and the step stand this far under the middle.</summary>
    internal const double WorkingBelowMiddle = 213;

    private const uint GrowMs = 300;

    /// <summary>Time for this page to be drawn before the start cover over it goes (Windows).</summary>
    private static readonly TimeSpan CoverStays = TimeSpan.FromMilliseconds(200);

    private bool _started;
#if WINDOWS
    private bool _introLoaded;
#endif
    private bool _introFailed;

    public StartupPage(StartupViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        if (_introFailed)
        {
            ShowPlainLogo();
        }

        Working.TranslationY = WorkingBelowMiddle;
        VersionLabel.Text = $"Version {AppInfo.Current.VersionString}"; // for the support call

#if ANDROID
        StartLogo.WidthRequest = StartLogo.HeightRequest = StartupScreen.SplashSize;
        StartLogo.IsVisible = true;
        Intro.Opacity = 0;
        StartupScreen.TakeOver(Opening, StartLogo, OnSplashGone);
#elif WINDOWS
        // The start cover shows the bar already, so this page starts with it.
        Working.Opacity = 1;
        StartLogo.WidthRequest = StartLogo.HeightRequest = FinishedLogoSize;
        StartLogo.IsVisible = !_introLoaded;
#endif

        // Not OnAppearing: on Windows it fires while Shell is still building its first navigation stack,
        // and navigating then throws "Pending Navigations still processing".
        Loaded += OnLoaded;
    }

#if ANDROID
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        StartupScreen.Leave();
    }
#endif

    private async void OnLoaded(object? sender, EventArgs e)
    {
        if (_started)
        {
            return;
        }

        _started = true;
#if WINDOWS
        Dispatcher.DispatchDelayed(CoverStays, UniversalPOS.App.Platforms.StartCover.TakeAway);
#endif
        if (_viewModel.IsReopening)
        {
            return; // Transfer, Reset or Restore opens the data and goes on; this page only shows it
        }

        try
        {
            var route = await _viewModel.InitializeAsync();
            if (route is not null)
            {
                // Queue the navigation after the current layout/navigation pass has finished.
                Dispatcher.Dispatch(async () =>
                {
                    await Shell.Current.GoToAsync(route);
                    if (_viewModel.RestoreMessage is { } message)
                    {
                        await Shell.Current.DisplayAlertAsync("Backup restored", message, "OK");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            StartupCrashLog.Write("StartupPage.OnLoaded", ex);
            throw;
        }
    }

    // The splash screen has gone and StartLogo stands in its place (Android only).
    private async void OnSplashGone()
    {
        try
        {
            await ShowNameAsync();
        }
        catch (Exception ex)
        {
            StartupCrashLog.Write("StartupPage.OnSplashGone", ex);
        }
    }

    /// <summary>Lets the logo grow to the size of the finished animation, then shows that finished picture over it, with the name.</summary>
    private async Task ShowNameAsync()
    {
        var scale = FinishedLogoSize / StartLogo.WidthRequest;
        if (Motion.Enabled)
        {
            await StartLogo.ScaleToAsync(scale, GrowMs, Easing.CubicInOut);
        }
        else
        {
            StartLogo.Scale = scale;
        }

        if (!_introFailed)
        {
            await FadeInAsync(Intro);
            StartLogo.IsVisible = false;
        }

        await FadeInAsync(Working);
    }

    private static async Task FadeInAsync(VisualElement view)
    {
        if (Motion.Enabled)
        {
            await view.FadeToAsync(1, Motion.ScreenMs);
        }

        view.Opacity = 1;
    }

    // Only the finished logo with the name: the splash screen or the start cover has shown the logo already, so it is not built again.
    private void OnIntroLoaded(object? sender, SKLottieAnimationLoadedEventArgs e)
    {
        Intro.IsAnimationEnabled = false;
        Intro.Progress = Intro.Duration;
#if WINDOWS
        _introLoaded = true;
        if (StartLogo is not null)
        {
            StartLogo.IsVisible = false;
        }
#endif
    }

    private void OnIntroFailed(object? sender, SKLottieAnimationFailedEventArgs e)
    {
        _introFailed = true;
        if (StartLogo is not null) // it can fail while the page is still being made
        {
            ShowPlainLogo();
        }
    }

    private void ShowPlainLogo()
    {
        Intro.IsVisible = false;
        StartLogo.IsVisible = true;
    }
}
