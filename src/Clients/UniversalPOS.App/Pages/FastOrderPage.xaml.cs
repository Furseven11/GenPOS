using System.ComponentModel;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Fast food and café: the till's view model with the menu board (docs/SPRINT-12.md §2). Layout only here.</summary>
public partial class FastOrderPage : ContentPage
{
    /// <summary>Below this width the order folds into a bar under the board.</summary>
    private const double SideBySideWidth = 820;

    private readonly TillViewModel _viewModel;
    private bool? _wide;

    public FastOrderPage(TillViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        viewModel.SetFastMode();
        Root.SizeChanged += (_, _) => Arrange();
        viewModel.PropertyChanged += OnChanged;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Unload();
        base.OnDisappearing();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TillViewModel.OrderOpen) or nameof(TillViewModel.Panel))
        {
            ShowPanes();
        }
    }

    private void Arrange()
    {
        var wide = Root.Width >= SideBySideWidth;
        if (_wide == wide || Root.Width <= 0)
        {
            return;
        }

        _wide = wide;
        Root.ColumnDefinitions.Clear();
        if (wide)
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(140)));
            Root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(360)));
        }
        else
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }

        Grid.SetColumn(MiddlePane, wide ? 1 : 0);
        Grid.SetColumn(OrderPane, wide ? 2 : 0);
        ShowPanes();
    }

    /// <summary>Wide: everything keeps its place. Handheld: the board or the open order, with the bar under the board.</summary>
    private void ShowPanes()
    {
        var wide = _wide != false;
        CategoryColumn.IsVisible = wide;
        CategoryRow.IsVisible = !wide && _viewModel.Panel is TillPanel.Tiles;
        OrderPane.IsVisible = wide || _viewModel.OrderOpen;
        MiddlePane.IsVisible = wide || !_viewModel.OrderOpen;
        CloseOrder.IsVisible = !wide;
        OrderBar.IsVisible = !wide && !_viewModel.OrderOpen && (_viewModel.Panel is TillPanel.Tiles or TillPanel.Held or TillPanel.Waiting);
    }
}
