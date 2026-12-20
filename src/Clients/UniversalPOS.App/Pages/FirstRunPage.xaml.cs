using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class FirstRunPage : ContentPage
{
    public FirstRunPage(FirstRunViewModel viewModel)
    {
        Resources.Add("IsNotNullConverter", new CommunityToolkit.Maui.Converters.IsNotNullConverter());
        InitializeComponent();
        BindingContext = viewModel;
    }
}
