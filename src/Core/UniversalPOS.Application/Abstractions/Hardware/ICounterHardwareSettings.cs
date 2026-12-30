using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Abstractions.Hardware;

/// <summary>The settings a counter keeps outside its database (docs/SPRINT-40.md): the receipt printer and the pause of the sign-in screen.</summary>
public interface ICounterHardwareSettings
{
    /// <summary>0 = only when Enter or Sign in is pressed.</summary>
    int AutoSignInMilliseconds { get; set; }

    CounterPrinter GetPrinter();

    /// <summary>A Bluetooth or USB printer stays the one that was chosen on the counter; only its paper and drawer change.</summary>
    void SavePrinter(CounterPrinter printer);
}
