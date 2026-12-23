using System.Windows.Input;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Controls;

/// <summary>Named groups of tiles that open a screen: the business screens and Settings share this one look.</summary>
public partial class TileSections : ContentView
{
    public static readonly BindableProperty SectionsProperty =
        BindableProperty.Create(nameof(Sections), typeof(IReadOnlyList<TileSection>), typeof(TileSections));

    public static readonly BindableProperty OpenCommandProperty =
        BindableProperty.Create(nameof(OpenCommand), typeof(ICommand), typeof(TileSections));

    public TileSections()
    {
        InitializeComponent();
    }

    public IReadOnlyList<TileSection>? Sections
    {
        get => (IReadOnlyList<TileSection>?)GetValue(SectionsProperty);
        set => SetValue(SectionsProperty, value);
    }

    /// <summary>Runs with the tapped <see cref="Tile"/>.</summary>
    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }
}
