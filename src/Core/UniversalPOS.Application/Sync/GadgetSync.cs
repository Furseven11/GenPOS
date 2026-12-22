using System.Text.Json;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Sync;

/// <summary>One row of the server's store log: a record the other devices of the store download.</summary>
/// <param name="Id">The uploaded event's id, so a repeated upload adds nothing.</param>
/// <param name="Shared">For every store of the business (ready-made packages).</param>
/// <param name="AggregateId">The document it belongs to.</param>
public sealed record CloudStoreEvent(Guid Id, Guid TenantId, Guid BranchId, bool Shared, string Kind, Guid AggregateId, Guid DeviceId, string PayloadJson,
    DateTimeOffset OccurredAt, DateTimeOffset ReceivedAt);

/// <summary>One step in the life of a unit, as kept for lookups and reports.</summary>
public sealed record CloudSerialEntry(Guid TenantId, Guid BranchId, string StoreName, Guid DeviceId, SerialEntryPayload Entry);

/// <summary>What one salesperson sold on one sale.</summary>
public sealed record CloudSalespersonRow(Guid UserId, string Name, decimal Quantity, decimal Amount, decimal Cost);

/// <summary>Server tables of Computers and gadgets (Sprint 14): <c>sync.store_events</c> and the reporting tables.</summary>
public interface ICloudGadgetStore
{
    /// <summary>Adds the event once; the same id again changes nothing.</summary>
    Task AppendAsync(CloudStoreEvent row, CancellationToken cancellationToken = default);

    /// <summary>Records of the store and the shared ones of the business, in log order.</summary>
    Task<IReadOnlyList<MasterChange>> AfterAsync(Guid tenantId, Guid branchId, long after, int max, CancellationToken cancellationToken = default);

    /// <summary>Adds each entry once.</summary>
    Task AddSerialsAsync(Guid tenantId, Guid branchId, Guid deviceId, IReadOnlyList<SerialEntryPayload> entries, CancellationToken cancellationToken = default);

    /// <summary>Every entry of the units with this serial (or second IMEI), in all stores of the business.</summary>
    Task<IReadOnlyList<CloudSerialEntry>> SerialEntriesAsync(Guid tenantId, string serial, CancellationToken cancellationToken = default);

    /// <summary>Replaces what is kept for the sale.</summary>
    Task SetSalespeopleAsync(Guid tenantId, Guid branchId, Guid saleId, DateTimeOffset occurredAt, IReadOnlyList<CloudSalespersonRow> rows,
        CancellationToken cancellationToken = default);
}

/// <summary>Server side of Computers and gadgets (docs/SPRINT-14.md §9). Business and store always come from the device's token.</summary>
public sealed class GadgetSyncHandler(ICloudGadgetStore store)
{
    public const string Stream = "store";
    public const int MaxUnits = 20;

    public async Task<PullResponse> PullAsync(Guid tenantId, Guid branchId, long after, int max, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(max, 1, PullMasterHandler.MaxPage);
        var rows = await store.AfterAsync(tenantId, branchId, Math.Max(0, after), take + 1, cancellationToken);
        var page = rows.Take(take).ToList();
        var changes = page.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            return new SyncChangeDto(r.Seq, r.Kind, r.Id, r.RowVersion, doc.RootElement.Clone());
        }).ToList();
        return new PullResponse(Stream, page.Count == 0 ? Math.Max(0, after) : page[^1].Seq, rows.Count > take, changes);
    }

    /// <summary>
    /// A unit in any store of the business, for a customer who bought it at another branch. The customer's name stays with the
    /// store that sold it.
    /// </summary>
    public async Task<SerialLookupResponse> FindSerialAsync(Guid tenantId, string? serial, CancellationToken cancellationToken = default)
    {
        string code;
        try
        {
            code = UnitSerial.Normalize(serial);
        }
        catch (Domain.Common.DomainException)
        {
            return new SerialLookupResponse([]);
        }

        var units = Units(await store.SerialEntriesAsync(tenantId, code, cancellationToken)).OrderByDescending(u => u.Unit.UpdatedAt).Take(MaxUnits)
            .Select(x => new SerialLookupUnit(x.StoreName, x.Unit.ProductId, x.Unit.Sku, x.Unit.ProductName, x.Unit.Serial, x.Unit.Serial2,
                SerialUnit.StateName(x.Unit.State), x.Unit.SupplierName, x.Unit.SaleNumber, x.Unit.SoldAt, x.Unit.ReplaceUntil, x.Unit.WarrantyUntil,
                x.Unit.WarrantyBy?.ToString(), x.Unit.Entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
                    .Select(e => new SerialLookupStep(e.OccurredAt, SerialUnit.EntryName(e.Type), e.DocumentNumber, NamesCustomer(e.Type) ? null : e.Party)).ToList()))
            .ToList();
        return new SerialLookupResponse(units);
    }

    private static bool NamesCustomer(SerialEntryType type) => type is not (SerialEntryType.Received or SerialEntryType.Registered or SerialEntryType.TransferIn
        or SerialEntryType.TransferOut or SerialEntryType.TransferBack or SerialEntryType.SentToSupplier or SerialEntryType.BackFromSupplier);

    /// <summary>Works units out from their entries, one per store, product and serial.</summary>
    internal static IEnumerable<(string StoreName, Guid BranchId, SerialUnit Unit)> Units(IEnumerable<CloudSerialEntry> entries) =>
        entries.GroupBy(e => (e.BranchId, e.Entry.ProductId, e.Entry.Serial)).Select(g =>
        {
            var first = g.First();
            var second = g.Select(e => e.Entry.Serial2).FirstOrDefault(s => s is not null);
            var unit = new SerialUnit(first.TenantId, first.BranchId, first.Entry.ProductId, first.Entry.Sku, first.Entry.ProductName,
                new UnitSerial(first.Entry.Serial, second));
            foreach (var e in g)
            {
                unit.Apply(e.Entry.ToEntry(e.DeviceId));
            }

            return (first.StoreName, first.BranchId, unit);
        });

    /// <summary>Files an uploaded record. Returns null when filed, otherwise why it is set aside.</summary>
    internal async Task<string?> FileAsync(Abstractions.Sync.PendingInboxEvent e, Guid tenantId, Guid branchId, CancellationToken ct)
    {
        try
        {
            Guid aggregate, device;
            var shared = false;
            IReadOnlyList<SerialEntryPayload> entries = [];
            switch (e.EventType)
            {
                case GadgetEvents.Serials:
                    var serials = Read<SerialsPayload>(e);
                    (aggregate, device) = (serials.Id, serials.DeviceId);
                    entries = serials.Entries;
                    foreach (var x in entries)
                    {
                        x.ToEntry(device);
                        _ = new SerialUnit(tenantId, branchId, x.ProductId, x.Sku, x.ProductName, new UnitSerial(x.Serial, x.Serial2));
                    }

                    break;
                case GadgetEvents.Quotation:
                    var quotation = Read<QuotationPayload>(e);
                    quotation.ToQuotation();

                    // Changed on any device of the store; a package on any device of the business.
                    (aggregate, device, shared) = (quotation.Id, e.SourceDeviceId, quotation.IsPackage);
                    break;
                case GadgetEvents.Job:
                    var job = Read<JobPayload>(e);
                    job.ToJob().Apply(job.ToEntry());
                    (aggregate, device) = (job.JobId, job.DeviceId);
                    break;
                case GadgetEvents.Reservation:
                    var reservation = Read<ReservationPayload>(e);
                    reservation.ToReservation().Apply(reservation.ToEntry());
                    (aggregate, device) = (reservation.ReservationId, reservation.DeviceId);
                    break;
                default:
                    var installment = Read<InstallmentPayload>(e);
                    installment.ToInstallment();
                    installment.ToEntry();
                    (aggregate, device) = (installment.InstallmentId, installment.DeviceId);
                    break;
            }

            if (device != e.SourceDeviceId)
            {
                return "The record is from another device than the one that sent it.";
            }

            await store.AppendAsync(new CloudStoreEvent(e.Id, tenantId, branchId, shared, e.EventType, aggregate, e.SourceDeviceId, e.PayloadJson, e.OccurredAt,
                e.ReceivedAt), ct);
            if (entries.Count > 0)
            {
                await store.AddSerialsAsync(tenantId, branchId, device, entries, ct);
            }

            return null;
        }
        catch (Exception ex) when (ex is Domain.Common.DomainException or ArgumentException or NullReferenceException)
        {
            return "Unreadable record: " + ex.Message;
        }
    }

    private static T Read<T>(Abstractions.Sync.PendingInboxEvent e) => JsonSerializer.Deserialize<T>(e.PayloadJson, GadgetEvents.Json)
                                                                      ?? throw new Domain.Common.DomainException("The record is empty.");
}
