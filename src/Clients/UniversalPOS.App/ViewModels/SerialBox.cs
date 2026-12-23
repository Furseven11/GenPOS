using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <param name="Text">As the app keeps it (two IMEIs in one text).</param>
public sealed record SerialItem(string Text, string Display)
{
    public static SerialItem From(string text) => new(text, text.Replace(UnitSerial.Pair.ToString(), " / ", StringComparison.Ordinal));
}

/// <summary>
/// The serial numbers of one line (docs/SPRINT-14.md §1): scan, type or tap one from the list; tap an added one to take it
/// off. A dual-SIM phone takes two scans. The same box is used by deliveries, transfers, the till, returns and claims.
/// </summary>
public sealed partial class SerialBox : ObservableObject
{
    private const int MaxChoices = 40;

    private IReadOnlyList<string> _choices = [];
    private bool _onlyChoices;

    /// <summary>The phone just scanned still waits for its second IMEI.</summary>
    private bool _waitsForSecond;

    /// <summary>A unit was added or taken off.</summary>
    public event EventHandler? Changed;

    public ObservableCollection<SerialItem> Items { get; } = [];

    /// <summary>Known units to tap instead of scanning, without the ones already added.</summary>
    public ObservableCollection<SerialItem> Choices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOn), nameof(Hint))]
    public partial SerialTracking Kind { get; set; }

    public bool IsOn => Kind != SerialTracking.None;

    [ObservableProperty]
    public partial string Entry { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => Error is not null;

    /// <summary>Units the line needs; 0 = the line follows what is scanned.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    public partial int Needed { get; set; }

    public bool HasChoices => Choices.Count > 0;

    public bool AsksSecond => _waitsForSecond;

    public string Hint => _waitsForSecond ? "Now scan the second IMEI of the same phone" : Kind switch
    {
        SerialTracking.Imei => "Scan or type the IMEI",
        SerialTracking.DualImei => "Scan the first IMEI",
        _ => "Scan or type the serial number",
    };

    public string CountText => Needed > 0 ? $"{Items.Count} of {Needed} serial numbers" : Items.Count == 1 ? "1 serial number" : $"{Items.Count} serial numbers";

    public IReadOnlyList<string> Texts => Items.Select(i => i.Text).ToList();

    /// <param name="choices">Units that can be tapped.</param>
    /// <param name="onlyChoices">Only units from <paramref name="choices"/> are accepted (returns, transfers).</param>
    public void Open(SerialTracking kind, IEnumerable<string>? serials = null, IReadOnlyList<string>? choices = null, bool onlyChoices = false, int needed = 0)
    {
        _waitsForSecond = false;
        _choices = choices ?? [];
        _onlyChoices = onlyChoices;
        Items.Clear();
        foreach (var s in serials ?? [])
        {
            Items.Add(SerialItem.From(s));
        }

        Kind = kind;
        Needed = needed;
        Error = null;
        Entry = string.Empty;
        Refresh();
    }

    /// <summary>Units to tap, when they are known only after the box is open.</summary>
    public void Offer(IReadOnlyList<string> choices)
    {
        _choices = choices;
        ShowChoices();
    }

    public void Close() => Open(SerialTracking.None);

    [RelayCommand]
    private void AddEntry()
    {
        var code = Entry;
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        if (Add(code))
        {
            Entry = string.Empty;
        }
    }

    /// <summary>Adds a scanned or typed serial. False, with <see cref="Error"/>, when it is not a serial for this line.</summary>
    public bool Add(string code)
    {
        Error = null;
        try
        {
            if (_onlyChoices)
            {
                return Take(UnitSerial.Normalize(code.Split(UnitSerial.Pair)[0]), code);
            }

            if (_waitsForSecond && Items.Count > 0)
            {
                var pair = UnitSerial.Parse($"{Items[^1].Text}{UnitSerial.Pair}{code}", Kind);
                Items[^1] = SerialItem.From(pair.Text);
                _waitsForSecond = false;
            }
            else
            {
                // A tapped or typed serial of a known unit brings the unit's second IMEI along.
                var first = UnitSerial.Normalize(code.Split(UnitSerial.Pair)[0]);
                var known = _choices.FirstOrDefault(c => c.Split(UnitSerial.Pair).Contains(first, StringComparer.Ordinal));
                var serial = UnitSerial.Parse(known ?? code, Kind);
                if (Has(serial.First) || (serial.Second is not null && Has(serial.Second)))
                {
                    Error = $"{serial.Display} is already on the list.";
                    return false;
                }

                Items.Add(SerialItem.From(serial.Text));
                _waitsForSecond = Kind == SerialTracking.DualImei && serial.Second is null;
            }
        }
        catch (DomainException ex)
        {
            Error = ex.Message;
            return false;
        }

        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool Take(string first, string code)
    {
        var known = _choices.FirstOrDefault(c => c == code || c.Split(UnitSerial.Pair).Contains(first, StringComparer.Ordinal));
        if (known is null || Items.Any(i => i.Text == known))
        {
            Error = known is null ? $"{first} is not one of these units." : $"{first} is already on the list.";
            return false;
        }

        Items.Add(SerialItem.From(known));
        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool Has(string serial) => Items.Any(i => i.Text.Split(UnitSerial.Pair).Contains(serial, StringComparer.Ordinal));

    [RelayCommand]
    private void Choose(SerialItem item)
    {
        _waitsForSecond = false;
        if (Add(item.Text))
        {
            Entry = string.Empty;
        }
    }

    [RelayCommand]
    private void Remove(SerialItem item)
    {
        _waitsForSecond = false;
        Error = null;
        Items.Remove(item);
        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The phone has one IMEI only: the next scan is another phone.</summary>
    [RelayCommand]
    private void SingleImei()
    {
        _waitsForSecond = false;
        Refresh();
    }

    partial void OnEntryChanged(string value) => ShowChoices();

    private void Refresh()
    {
        ShowChoices();
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(AsksSecond));
    }

    private void ShowChoices()
    {
        var typed = Entry.Trim();
        Choices.Clear();
        foreach (var c in _choices.Where(c => Items.All(i => i.Text != c) && c.Contains(typed, StringComparison.OrdinalIgnoreCase)).Take(MaxChoices))
        {
            Choices.Add(SerialItem.From(c));
        }

        OnPropertyChanged(nameof(HasChoices));
    }
}
