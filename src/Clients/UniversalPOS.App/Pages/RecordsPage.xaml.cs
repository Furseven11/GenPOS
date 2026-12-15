using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class RecordsPage : ContentPage
{
    public RecordsPage(RecordsViewModel viewModel)
    {
        Resources.Add("IsNotNullOrEmptyConverter", new CommunityToolkit.Maui.Converters.IsStringNotNullOrEmptyConverter());
        InitializeComponent();
        BindingContext = viewModel;
    }
}
