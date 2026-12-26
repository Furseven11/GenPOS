using UniversalPOS.App.ViewModels;
using UniversalPOS.SampleStore;

namespace UniversalPOS.App.Beta;

/// <summary>The card at the top of the Beta app's first screen. Everything below it is the live app's own first screen.</summary>
public sealed class SampleStoreCard : Border
{
    private SampleStoreCard(SampleStoreViewModel viewModel)
    {
        BindingContext = viewModel;
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        Style = (Style)resources["Card"];
        Padding = 16;

        var fill = new Button { Text = "Fill with a sample store" };
        fill.Command = viewModel.FillCommand;
        fill.SetBinding(IsVisibleProperty, static (SampleStoreViewModel v) => v.IsNotBusy);

        var step = new Label();
        step.SetBinding(Label.TextProperty, static (SampleStoreViewModel v) => v.Step);
        var bar = new ProgressBar { ProgressColor = (Color)resources["Primary"] };
        bar.SetBinding(ProgressBar.ProgressProperty, static (SampleStoreViewModel v) => v.Done);
        var working = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { step, bar, new Label { Text = "This can take a few minutes. Keep the app open.", Style = (Style)resources["Caption"] } },
        };
        working.SetBinding(IsVisibleProperty, static (SampleStoreViewModel v) => v.IsBusy);

        var error = new Label { TextColor = (Color)resources["Danger"] };
        error.SetBinding(Label.TextProperty, static (SampleStoreViewModel v) => v.ErrorMessage);
        error.SetBinding(IsVisibleProperty, static (SampleStoreViewModel v) => v.HasError);

        Content = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                new Label { Text = "Test with sample data", FontFamily = "InterBold", FontSize = 18, TextColor = (Color)resources["Heading"] },
                new Label
                {
                    Text = $"Over 400 products with stock, customers with utang, suppliers, expenses and {SampleStoreBuilder.DaysOfSales} days of sales. All of it is made up.",
                },
                fill,
                working,
                error,
            },
        };
    }

    /// <summary>Puts the card under the name at the top, and closes the rest of the screen while the store is being filled.</summary>
    public static void AddTo(ContentPage page)
    {
        if (page.Content is not ScrollView { Content: VerticalStackLayout list })
        {
            throw new InvalidOperationException("The first screen changed: the sample store card has no place on it.");
        }

        var viewModel = IPlatformApplication.Current!.Services.GetRequiredService<SampleStoreViewModel>();
        var others = list.Children.OfType<VisualElement>().ToList();
        list.Insert(1, new SampleStoreCard(viewModel));
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageViewModel.IsBusy))
            {
                others.ForEach(o => o.IsEnabled = !viewModel.IsBusy);
            }
        };
    }
}
