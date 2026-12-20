using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class OpenSackPage : ContentPage
{
    public OpenSackPage(OpenSackViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
