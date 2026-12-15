using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class PrinterSettingsPage : ContentPage
{
    public PrinterSettingsPage(PrinterSettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        viewModel.Load();
    }
}
