using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

/// <summary>What happens to one unit in the current step.</summary>
internal sealed record SerialChange(Guid ProductId, string Sku, string ProductName, UnitSerial Serial, SerialEntryType Type, Guid? DocumentId = null,
    string? DocumentNumber = null, string? Party = null, string? Note = null, WarrantyDates? Warranty = null)
{
    public static SerialChange For(SerialUnit unit, SerialEntryType type, Guid? documentId = null, string? documentNumber = null, string? party = null,
        string? note = null, WarrantyDates? warranty = null) =>
        new(unit.ProductId, unit.Sku, unit.ProductName, unit.UnitSerial, type, documentId, documentNumber, party, note, warranty);
}

/// <summary>
/// Writes the store's serial number history (docs/SPRINT-14.md §1). Handlers check serials before their unit of work and record
/// what happened inside it, next to the stock movements. It never changes stock.
/// </summary>
public sealed class SerialLedger(ISerialRepository serials, IUserRepository users, IOutboxWriter outbox, IIdGenerator ids)
{
    /// <summary>
    /// Reads scanned or typed serials of one line. A dual-SIM phone scanned by its second IMEI is found by either, so both
    /// always point at the same unit.
    /// </summary>
    internal async Task<IReadOnlyList<UnitSerial>> ReadAsync(Guid branchId, Guid productId, string productName, SerialTracking kind,
        IEnumerable<string>? values, CancellationToken ct)
    {
        var parsed = Rule(() => UnitSerial.ParseAll(values, kind, productName));
        var result = new List<UnitSerial>();
        foreach (var serial in parsed)
        {
            var known = (await serials.FindAsync(branchId, serial.First, ct)).FirstOrDefault(u => u.ProductId == productId)?.UnitSerial ?? serial;
            if (result.Any(r => r.First == known.First))
            {
                throw new ValidationException($"{productName}: {serial.Display} is the same unit as another one scanned.");
            }

            result.Add(known);
        }

        return result;
    }

    /// <summary>One serial for each unit: as many as the quantity when <paramref name="exact"/>, otherwise at most.</summary>
    internal static void CheckCount(string productName, int serials, decimal quantityInBase, bool exact)
    {
        if (quantityInBase != decimal.Truncate(quantityInBase) && (exact || serials > 0))
        {
            throw new ValidationException($"{productName} has serial numbers, so it is counted in whole units.");
        }

        if (serials > quantityInBase || (exact && serials != quantityInBase))
        {
            throw new ValidationException(string.Create(CultureInfo.InvariantCulture,
                $"{productName}: {quantityInBase:0.###} {(quantityInBase == 1 ? "unit" : "units")} but {serials} serial {(serials == 1 ? "number" : "numbers")}."));
        }
    }

    internal Task<SerialUnit?> UnitAsync(Guid branchId, Guid productId, UnitSerial serial, CancellationToken ct) =>
        serials.GetAsync(SerialUnit.IdFor(branchId, productId, serial.First), ct);

    /// <summary>Refuses a unit this device knows is not for sale. A serial never seen before sells and is listed for a manager.</summary>
    /// <param name="reservationId">The reservation being picked up, whose units are set aside for exactly this.</param>
    internal async Task EnsureCanLeaveAsync(Guid branchId, Guid productId, string productName, IEnumerable<UnitSerial> units, Guid? reservationId,
        CancellationToken ct)
    {
        foreach (var serial in units)
        {
            if (await UnitAsync(branchId, productId, serial, ct) is not { } unit || unit.State == SerialState.InStock)
            {
                continue;
            }

            if (unit.State == SerialState.SetAside)
            {
                var holder = unit.Entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).Last(e => e.Type == SerialEntryType.SetAside);
                if (holder.DocumentId == reservationId && reservationId is not null)
                {
                    continue;
                }

                throw new ValidationException($"{productName} {serial.Display} is set aside for {holder.Party ?? "a customer"} ({holder.DocumentNumber}).");
            }

            throw new ValidationException($"{productName} {serial.Display}: {Where(unit)}. If it is really here, ask a manager to add it again in Serial numbers.");
        }
    }

    internal async Task EnsureNotHereAsync(Guid branchId, Guid productId, string productName, IEnumerable<UnitSerial> units, CancellationToken ct)
    {
        foreach (var serial in units)
        {
            if (await UnitAsync(branchId, productId, serial, ct) is { CanBeSold: true })
            {
                throw new ValidationException($"{productName}: {serial.Display} is already in stock.");
            }
        }
    }

    internal static string Where(SerialUnit unit) => unit.State switch
    {
        SerialState.Sold => $"already sold ({unit.SaleNumber ?? "no sale number"})",
        SerialState.Moved => "sent to another branch",
        SerialState.Removed => "taken out of stock",
        SerialState.InService => "here for a claim or repair",
        SerialState.Defective => "a bad unit, not for sale",
        SerialState.AtSupplier => "at the supplier",
        _ => SerialUnit.StateName(unit.State).ToLowerInvariant(),
    };

    /// <summary>Call inside the unit of work of the step that moved the units.</summary>
    internal async Task RecordAsync(Actor actor, DateTimeOffset now, IReadOnlyCollection<SerialChange> changes, CancellationToken ct)
    {
        if (changes.Count == 0)
        {
            return;
        }

        var userName = (await users.GetAsync(actor.UserId, ct))?.DisplayName;
        var sent = new List<SerialEntryPayload>();
        foreach (var c in changes)
        {
            var unit = await UnitAsync(actor.BranchId, c.ProductId, c.Serial, ct);
            if (unit is null)
            {
                unit = Rule(() => new SerialUnit(actor.TenantId, actor.BranchId, c.ProductId, c.Sku, c.ProductName, c.Serial));
                serials.Add(unit);
            }

            var entry = Rule(() => new SerialEntry(ids.NewId(), c.Type, actor.DeviceId, actor.UserId, userName,
                GadgetTime.After(now, unit.Entries.Select(e => e.OccurredAt)), c.DocumentId, c.DocumentNumber, c.Party, c.Note, c.Warranty?.ReplaceUntil,
                c.Warranty?.Until, c.Warranty?.By));
            unit.Apply(entry, c.Serial.Second);
            sent.Add(new SerialEntryPayload(entry.Id, unit.ProductId, unit.Sku, unit.ProductName, unit.Serial, unit.Serial2, entry.Type, entry.UserId,
                entry.UserName, entry.OccurredAt, entry.DocumentId, entry.DocumentNumber, entry.Party, entry.Note, entry.ReplaceUntil, entry.WarrantyUntil,
                entry.WarrantyBy));
        }

        foreach (var part in sent.Chunk(SerialsPayload.MaxEntries))
        {
            var id = ids.NewId();
            await outbox.EnqueueAsync(GadgetEvents.Serials, "serials", id, new SerialsPayload(id, actor.TenantId, actor.BranchId, actor.DeviceId, part), ct);
        }
    }
}

internal static class GadgetTime
{
    /// <summary>
    /// The time of a new entry: now, or just after the last one this device knows. Steps done in the same moment, or after a
    /// device whose clock is ahead, keep the order they really happened in.
    /// </summary>
    public static DateTimeOffset After(DateTimeOffset now, IEnumerable<DateTimeOffset> known)
    {
        var last = known.DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return now > last ? now : last.AddMilliseconds(1);
    }
}
