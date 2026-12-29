using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Controls;

/// <summary>
/// Finds an item to put on a delivery, a transfer, a quotation and so on: scan, type, or tap a category and pick from its
/// list. Its BindingContext is the screen's <see cref="StockProductPicker"/>.
/// </summary>
public partial class ItemPickerView : ContentView
{
    public static readonly BindableProperty PlaceholderProperty = BindableProperty.Create(nameof(Placeholder), typeof(string), typeof(ItemPickerView),
        propertyChanged: (view, _, text) => ((ItemPickerView)view).Box.Placeholder = (string?)text);

    public ItemPickerView()
    {
        InitializeComponent();
        Loaded += (_, _) => (BindingContext as StockProductPicker)?.LoadCommand.Execute(null);
    }

    public string? Placeholder
    {
        get => (string?)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }
}
