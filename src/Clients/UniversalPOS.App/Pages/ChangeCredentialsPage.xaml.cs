using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ChangeCredentialsPage : ContentPage
{
    public ChangeCredentialsPage(ChangeCredentialsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
