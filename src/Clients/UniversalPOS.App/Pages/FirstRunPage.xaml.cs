using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class FirstRunPage : ContentPage
{
    public FirstRunPage(FirstRunViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
#if BETA
        UniversalPOS.App.Beta.SampleStoreCard.AddTo(this);
#endif
    }
}
