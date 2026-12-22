using System.Text.Json;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Gadgets;

/// <summary>
/// Device side of the store download (docs/SPRINT-14.md §9): shows here what the other devices of the store did with serials,
/// quotations, jobs, reservations and installments. It never changes stock or the drawer. This device's own records come back
/// too and change nothing, except after a restore, when they fill in what the backup did not have.
/// </summary>
public sealed class GadgetApplier(ISerialRepository serials, IGadgetRepository gadgets)
{
    public async Task ApplyAsync(SyncChangeDto change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        switch (change.Kind)
        {
            case GadgetEvents.Serials:
                var units = Read<SerialsPayload>(change);
                foreach (var e in units.Entries)
                {
                    var unit = await serials.GetAsync(SerialUnit.IdFor(units.BranchId, e.ProductId, e.Serial), ct);
                    if (unit is null)
                    {
                        unit = new SerialUnit(units.TenantId, units.BranchId, e.ProductId, e.Sku, e.ProductName, new UnitSerial(e.Serial, e.Serial2));
                        serials.Add(unit);
                    }

                    unit.Apply(e.ToEntry(units.DeviceId), e.Serial2);
                }

                break;

            case GadgetEvents.Quotation:
                var quotation = Read<QuotationPayload>(change);
                var known = await gadgets.GetQuotationAsync(quotation.Id, ct);
                if (known is null)
                {
                    gadgets.Add(quotation.ToQuotation());
                }
                else if (quotation.RowVersion > known.RowVersion
                         || (quotation.RowVersion == known.RowVersion && quotation.UpdatedAt.ToUniversalTime() > known.UpdatedAt))
                {
                    quotation.ToQuotation(known);
                }

                break;

            case GadgetEvents.Job:
                var jobRecord = Read<JobPayload>(change);
                var job = await gadgets.GetJobAsync(jobRecord.JobId, ct);
                if (job is null)
                {
                    job = jobRecord.ToJob();
                    gadgets.Add(job);
                }

                job.Apply(jobRecord.ToEntry());
                break;

            case GadgetEvents.Reservation:
                var reservationRecord = Read<ReservationPayload>(change);
                var reservation = await gadgets.GetReservationAsync(reservationRecord.ReservationId, ct);
                if (reservation is null)
                {
                    reservation = reservationRecord.ToReservation();
                    gadgets.Add(reservation);
                }

                reservation.Apply(reservationRecord.ToEntry());
                break;

            case GadgetEvents.Installment:
                var installmentRecord = Read<InstallmentPayload>(change);
                var installment = await gadgets.GetInstallmentAsync(installmentRecord.InstallmentId, ct);
                if (installment is null)
                {
                    installment = installmentRecord.ToInstallment();
                    gadgets.Add(installment);
                }

                if (installmentRecord.ToEntry() is { } entry)
                {
                    installment.Apply(entry);
                }

                break;
        }
    }

    private static T Read<T>(SyncChangeDto change) => change.Payload.Deserialize<T>(GadgetEvents.Json)
                                                      ?? throw new Domain.Common.DomainException("The record is empty.");
}
