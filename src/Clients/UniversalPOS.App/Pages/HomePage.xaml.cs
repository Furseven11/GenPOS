using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Home dashboard: greeting, today's numbers, quick actions and what needs attention.</summary>
public partial class HomePage : ContentPage
{
    /// <summary>From this width "Needs attention" and "Top products today" sit side by side.</summary>
    private const double TwoCardsWidth = 760;

    private readonly HomeViewModel _viewModel;
    private bool? _twoCards;

    public HomePage(HomeViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        LowerCards.SizeChanged += (_, _) => ArrangeLowerCards();
        TopProductsCard.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsVisible))
            {
                ArrangeLowerCards();
            }
        };
    }

    private void ArrangeLowerCards()
    {
        if (LowerCards.Width <= 0)
        {
            return;
        }

        var two = TopProductsCard.IsVisible && LowerCards.Width >= TwoCardsWidth;
        if (_twoCards == two)
        {
            return;
        }

        _twoCards = two;
        LowerCards.ColumnDefinitions = two
            ? [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)]
            : [new ColumnDefinition(GridLength.Star)];
        Grid.SetColumn(TopProductsCard, two ? 1 : 0);
        Grid.SetRow(TopProductsCard, two ? 0 : 1);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.RefreshCommand.ExecuteAsync(null);
        await _viewModel.AskWhatIsSoldAsync();
    }
}
