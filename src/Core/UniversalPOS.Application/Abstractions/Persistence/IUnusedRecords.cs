namespace UniversalPOS.Application.Abstractions.Persistence;

public enum UnusedRecordResult
{
    /// <summary>This device has no such record (any more).</summary>
    NotHere = 1,

    /// <summary>Something on this device names it, so it was left as it is.</summary>
    InUse = 2,
}

/// <summary>Takes a master record that the owner deleted completely off this device (docs/SPRINT-28.md).</summary>
public interface IUnusedRecords
{
    /// <summary>Inside a unit of work. Removes the record with its own barcodes and prices, but only when nothing else on this device names it.</summary>
    /// <param name="kind">product, category, brand, customer or supplier.</param>
    Task<UnusedRecordResult> RemoveAsync(string kind, Guid id, CancellationToken cancellationToken = default);
}
