using System.ComponentModel;
using UniversalPOS.App.Services;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class KioskPage : ContentPage
{
    /// <summary>The exit menu closes by itself, so a customer never finds it open.</summary>
    private static readonly TimeSpan MenuStays = TimeSpan.FromMinutes(1);

    private readonly KioskViewModel _viewModel;
    private IDispatcherTimer? _closeMenu;

    public KioskPage(KioskViewModel viewModel)
    {
        KioskScreen.Prepare();
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        viewModel.PropertyChanged += OnChanged;
        Page.ProcessTerminated += (_, _) => Reload();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        KioskScreen.Enter();
        await _viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Unload();
        KioskScreen.Leave();
        base.OnDisappearing();
    }

    // The way out is the exit menu.
    protected override bool OnBackButtonPressed() => true;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(KioskViewModel.PageAddress):
                Reload();
                break;
            case nameof(KioskViewModel.MenuOpen):
                _closeMenu ??= MakeTimer();
                _closeMenu.Stop();
                if (_viewModel.MenuOpen)
                {
                    _closeMenu.Start();
                    PinEntry.Focus();
                }
                else
                {
                    PinEntry.Unfocus();
                }

                break;
            default:
                break;
        }
    }

    private IDispatcherTimer MakeTimer()
    {
        var timer = Dispatcher.CreateTimer();
        timer.Interval = MenuStays;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => _viewModel.CloseMenuCommand.Execute(null);
        return timer;
    }

    private void Reload()
    {
        if (_viewModel.PageAddress is { } address)
        {
            Page.Source = new UrlWebViewSource { Url = address.AbsoluteUri };
        }
    }

    // The web view shows our page and nothing else.
    private void OnNavigating(object? sender, WebNavigatingEventArgs e) =>
        e.Cancel = _viewModel.PageAddress is { } own && !string.Equals(e.Url, own.AbsoluteUri, StringComparison.OrdinalIgnoreCase);

    private void OnNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result is WebNavigationResult.Failure or WebNavigationResult.Timeout)
        {
            Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(3), Reload);
        }
    }
}
