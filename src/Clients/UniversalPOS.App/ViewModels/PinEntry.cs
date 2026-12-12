using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UniversalPOS.App.ViewModels;

/// <summary>An on-screen PIN pad (touch terminals) that also accepts typing in the PIN box.</summary>
public sealed partial class PinEntry : ObservableObject
{
    public const int MaxLength = 12;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Masked))]
    public partial string Value { get; set; } = string.Empty;

    public string Masked => new('●', Value.Length);

    [RelayCommand]
    private void Digit(string? digit)
    {
        if (digit is { Length: 1 } && char.IsAsciiDigit(digit[0]) && Value.Length < MaxLength)
        {
            Value += digit;
        }
    }

    [RelayCommand]
    private void Backspace()
    {
        if (Value.Length > 0)
        {
            Value = Value[..^1];
        }
    }

    [RelayCommand]
    public void Clear() => Value = string.Empty;
}
