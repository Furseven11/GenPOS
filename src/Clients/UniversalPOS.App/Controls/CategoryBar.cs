using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Controls;

/// <summary>
/// The category buttons of a <see cref="CategoryFilter"/> (its BindingContext). Phones and the Z108 have one row that slides
/// sideways; a PC, where sliding needs a mouse wheel, shows two rows and a button for the rest.
/// </summary>
public sealed class CategoryBar : ContentView
{
    private const double TwoRows = 86;

    /// <summary>All rows, still leaving room for the list below; more than this scrolls.</summary>
    private const double MostRows = 270;

    public CategoryBar()
    {
        Layout chips = DeviceInfo.Idiom == DeviceIdiom.Desktop
            ? new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start }
            : new HorizontalStackLayout { Spacing = 0 };
        BindableLayout.SetItemTemplate(chips, new DataTemplate(() => ChipButton()));
        chips.SetBinding(BindableLayout.ItemsSourceProperty, static (CategoryFilter f) => f.Chips);
        Content = chips is FlexLayout
            ? Rows(chips)
            : new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = chips };
        this.SetBinding(IsVisibleProperty, static (CategoryFilter f) => f.HasChips);
    }

    private static VerticalStackLayout Rows(Layout chips)
    {
        var all = false;
        var scroll = new ScrollView { Content = chips };
        var more = new Button { Style = Find<Style>("SecondaryButton"), FontSize = 14, MinimumHeightRequest = 32, HeightRequest = 32, Padding = new Thickness(10, 0),
                                BorderWidth = 0, BackgroundColor = Colors.Transparent, TextColor = Find<Color>("Primary"), HorizontalOptions = LayoutOptions.Start };
        void Fit()
        {
            scroll.HeightRequest = Math.Min(chips.Height, all ? MostRows : TwoRows);
            more.IsVisible = chips.Height > TwoRows;
            more.Text = all ? "Fewer categories" : "More categories";
        }

        chips.SizeChanged += (_, _) => Fit();
        more.Clicked += (_, _) =>
        {
            all = !all;
            Fit();
        };
        return new VerticalStackLayout { Spacing = 0, Children = { scroll, more } };
    }

    private Button ChipButton()
    {
        var button = new Button
        {
            Style = Find<Style>("SecondaryButton"),
            FontSize = 15,
            MinimumHeightRequest = 40,
            HeightRequest = 40,
            Padding = new Thickness(14, 2),
            CornerRadius = 20,
            Margin = new Thickness(0, 0, 8, 4),
        };
        FlexLayout.SetShrink(button, 0);
        button.SetBinding(Button.TextProperty, static (ChipRow c) => c.Title);
        button.Clicked += (_, _) => (BindingContext as CategoryFilter)?.PickCommand.Execute(button.BindingContext as ChipRow);
        var selected = new DataTrigger(typeof(Button)) { Binding = BindingBase.Create(static (ChipRow c) => c.IsSelected), Value = true };
        selected.Setters.Add(new Setter { Property = BackgroundColorProperty, Value = Find<Color>("Teal") });
        selected.Setters.Add(new Setter { Property = Button.BorderColorProperty, Value = Find<Color>("Teal") });
        selected.Setters.Add(new Setter { Property = Button.TextColorProperty, Value = Colors.White });
        button.Triggers.Add(selected);
        return button;
    }

    private static T Find<T>(string key) => (T)Microsoft.Maui.Controls.Application.Current!.Resources[key];
}
