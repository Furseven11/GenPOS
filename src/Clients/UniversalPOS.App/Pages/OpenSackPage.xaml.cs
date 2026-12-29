using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class OpenSackPage : ContentPage, IQueryAttributable
{
    private readonly OpenSackViewModel _viewModel;

    public OpenSackPage(OpenSackViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query) => _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
}
