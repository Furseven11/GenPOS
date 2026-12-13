using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class TillPage : ContentPage
{
    /// <summary>Below this width (the Z108's portrait screen) the cart sits above the tiles instead of beside them.</summary>
    private const double SideBySideWidth = 900;

    private readonly TillViewModel _viewModel;
    private bool? _wide;

    public TillPage(TillViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Root.SizeChanged += (_, _) => Arrange();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ScanEntry.Focus();
        await _viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Unload();
        base.OnDisappearing();
    }

    /// <summary>Layout only: two columns on wide screens, two rows on narrow ones.</summary>
    private void Arrange()
    {
        var wide = Root.Width >= SideBySideWidth;
        if (_wide == wide || Root.Width <= 0)
        {
            return;
        }

        _wide = wide;
        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
        if (wide)
        {
            // Products on the left, the sale on the right.
            Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(3, GridUnitType.Star)));
            Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(2, GridUnitType.Star)));
            Root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            Grid.SetRow(SidePane, 0);
            Grid.SetColumn(SidePane, 0);
            Grid.SetRow(CartPane, 0);
            Grid.SetColumn(CartPane, 1);
        }
        else
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Root.RowDefinitions.Add(new RowDefinition(new GridLength(5, GridUnitType.Star)));
            Root.RowDefinitions.Add(new RowDefinition(new GridLength(6, GridUnitType.Star)));
            Grid.SetRow(CartPane, 0);
            Grid.SetColumn(CartPane, 0);
            Grid.SetRow(SidePane, 1);
            Grid.SetColumn(SidePane, 0);
        }
    }
}
