namespace UniversalPOS.Contracts.Sync;

// Sprint 10 Step 3c: restore a counter from the cloud. Each device uploads a snapshot of its numbering and accumulated
// totals; a replacement counter in the same store can continue a blocked one from its last snapshot.

/// <summary>A terminal's accumulated totals (they only grow).</summary>
public sealed record TerminalTotalsDto(
    decimal GrandTotal,
    decimal GrossSales,
    decimal RegularDiscounts,
    decimal SpecialDiscounts,
    decimal VatExemptions,
    decimal VatableSales,
    decimal Vat,
    decimal VatExemptSales,
    decimal ZeroRatedSales,
    decimal Voids,
    decimal Returns,
    long Invoices,
    long VoidCount,
    long ReturnCount);

/// <param name="SnapshotNo">The sum of every last number: it grows with every numbered document, so the newest snapshot wins.</param>
/// <param name="Series">Last number issued per series (Invoice, Void, Return, ZReading, Shift, CashSlip).</param>
public sealed record TerminalStateDto(Guid DeviceId, long SnapshotNo, IReadOnlyDictionary<string, long> Series, TerminalTotalsDto Totals,
    DateTimeOffset At);

/// <summary>Another counter of this store that a replacement could continue.</summary>
public sealed record CounterChoiceDto(Guid DeviceId, string DeviceName, string Status, DateTimeOffset? LastUploadAt, TerminalStateDto? State,
    Guid? ContinuedBy);

public sealed record CounterChoicesResponse(IReadOnlyList<CounterChoiceDto> Counters);

public sealed record TakeOverResponse(Guid FromDeviceId, string FromDeviceName, TerminalStateDto State);
