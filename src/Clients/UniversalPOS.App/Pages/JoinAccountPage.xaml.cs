using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class JoinAccountPage : ContentPage
{
    public JoinAccountPage(JoinAccountViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
