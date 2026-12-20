using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ApprovalPage : ContentPage
{
    public ApprovalPage(ApprovalViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
        PinPad.SubmitCommand = viewModel.ApproveCommand;
    }

    public ApprovalViewModel ViewModel { get; }

    protected override bool OnBackButtonPressed()
    {
        ViewModel.Cancel();
        return true;
    }
}
