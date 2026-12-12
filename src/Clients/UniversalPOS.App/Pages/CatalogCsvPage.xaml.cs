using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class CatalogCsvPage : ContentPage
{
    public CatalogCsvPage(CatalogCsvViewModel viewModel)
    {
        Resources.Add("IsNotNullConverter", new CommunityToolkit.Maui.Converters.IsNotNullConverter());
        InitializeComponent();
        BindingContext = viewModel;
    }
}
