using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class FirstRunPage : ContentPage
{
    public FirstRunPage(FirstRunViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
