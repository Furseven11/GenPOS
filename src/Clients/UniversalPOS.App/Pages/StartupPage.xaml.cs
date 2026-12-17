using UniversalPOS.App.Services;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class StartupPage : ContentPage
{
    private readonly StartupViewModel _viewModel;
    private bool _started;

    public StartupPage(StartupViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;

        // Not OnAppearing: on Windows it fires while Shell is still building its first navigation stack,
        // and navigating then throws "Pending Navigations still processing".
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        if (_started)
        {
            return;
        }

        _started = true;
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
}
