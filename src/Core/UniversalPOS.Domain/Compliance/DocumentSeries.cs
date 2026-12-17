using System.Globalization;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Compliance;

public enum SeriesType
{
    Invoice = 1,
    Void = 2,
    Return = 3,

    /// <summary>The Z-counter: one per Z-reading, never reset.</summary>
    ZReading = 4,

    /// <summary>Shift numbers of the terminal.</summary>
    Shift = 5,

    /// <summary>Cash in / cash out / no-sale slips.</summary>
    CashSlip = 6,
}

/// <summary>
/// One gap-free, zero-padded number series per terminal and document type. The next number is taken in the same
/// transaction as the document, so a failed document uses no number; a series never restarts.
/// </summary>
public sealed class DocumentSeries : Entity, ITenantOwned
{
    public const int Width = 10;

    public DocumentSeries(Guid id, Guid tenantId, Guid deviceId, SeriesType type)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        Type = type;
    }

    private DocumentSeries() { }

    public Guid TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    public SeriesType Type { get; private set; }

    public long LastNumber { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public string Next()
    {
        LastNumber++;
        RowVersion++;
        return Format(LastNumber);
    }

    /// <summary>
    /// After a restore from an older backup: the numbers up to <paramref name="lastIssued"/> were already issued on the lost
    /// device, so the series continues after them instead of issuing them twice. Never moves back.
    /// </summary>
    /// <returns>The skipped range (first, last), or null when nothing was skipped.</returns>
    public (long First, long Last)? SkipTo(long lastIssued)
    {
        if (lastIssued <= LastNumber)
        {
            return null;
        }

        var first = LastNumber + 1;
        LastNumber = lastIssued;
        RowVersion++;
        return (first, lastIssued);
    }

    public static string Format(long number) => number.ToString(new string('0', Width), CultureInfo.InvariantCulture);
}
