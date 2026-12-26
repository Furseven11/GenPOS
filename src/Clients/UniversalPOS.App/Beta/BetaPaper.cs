using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.App.Beta;

/// <summary>Printed above and below everything the Beta app prints, so its paper is never taken for a real sale.</summary>
internal static class BetaPaper
{
    public static IReadOnlyList<ReceiptLine> Mark { get; } =
    [
        new ReceiptTextLine("*** BETA TEST ***", ReceiptAlignment.Center, Bold: true, DoubleSize: true),
        new ReceiptTextLine("NOT VALID - NO REAL SALE", ReceiptAlignment.Center, Bold: true),
    ];
}
