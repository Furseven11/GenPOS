using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class HomePage : ContentPage
{
    private readonly HomeViewModel _viewModel;
    private IDispatcherTimer? _clock;

    public HomePage(HomeViewModel viewModel)
    {
        Resources.Add("IsNotNullConverter", new CommunityToolkit.Maui.Converters.IsNotNullConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Tick();
        _clock ??= Dispatcher.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(15);
        _clock.Tick -= OnClockTick;
        _clock.Tick += OnClockTick;
        _clock.Start();
        await _viewModel.RefreshCommand.ExecuteAsync(null);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _clock?.Stop();
    }

    private void OnClockTick(object? sender, EventArgs e) => _viewModel.Tick();
}
