using System.ComponentModel;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Ready list (docs/SPRINT-12.md §4). Three columns side by side, one at a time on a handheld.</summary>
public partial class ReadyListPage : ContentPage
{
    private const double SideBySideWidth = 760;
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(15);

    private readonly ReadyListViewModel _viewModel;
    private IDispatcherTimer? _timer;
    private bool _wide = true;

    public ReadyListPage(ReadyListViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Root.SizeChanged += (_, _) => Arrange();
        viewModel.PropertyChanged += OnChanged;
        Arrange();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = RefreshEvery;
        _timer.Tick += OnTick;
        _timer.Start();
        await _viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        if (_timer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnTick;
            _timer = null;
        }

        base.OnDisappearing();
    }

    private async void OnTick(object? sender, EventArgs e) => await _viewModel.LoadAsync();

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReadyListViewModel.Column))
        {
            Arrange();
        }
    }

    private void Arrange()
    {
        _wide = Root.Width <= 0 ? _wide : Root.Width >= SideBySideWidth;
        Tabs.IsVisible = !_wide;
        var count = _wide ? 3 : 1;
        if (Columns.ColumnDefinitions.Count != count)
        {
            Columns.ColumnDefinitions.Clear();
            for (var i = 0; i < count; i++)
            {
                Columns.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            }
        }

        Border[] panes = [PreparingColumn, ReadyColumn, ClaimedColumn];
        for (var i = 0; i < panes.Length; i++)
        {
            Grid.SetColumn(panes[i], _wide ? i : 0);
            panes[i].IsVisible = _wide || i == _viewModel.Column;
        }
    }
}
