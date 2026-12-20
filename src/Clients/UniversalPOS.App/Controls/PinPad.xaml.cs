using System.Windows.Input;

namespace UniversalPOS.App.Controls;

/// <summary>PIN box plus on-screen digits. BindingContext is a <see cref="ViewModels.PinEntry"/>.</summary>
public partial class PinPad : ContentView
{
    public PinPad()
    {
        InitializeComponent();
    }

    /// <summary>Runs when Enter is pressed in the PIN box (hardware keyboard).</summary>
    public ICommand? SubmitCommand
    {
        get => PinBox.ReturnCommand;
        set => PinBox.ReturnCommand = value;
    }
}
