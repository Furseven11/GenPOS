using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class KioskSetupPage : ContentPage
{
    public KioskSetupPage(KioskSetupViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
