using System.Text.Json;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Portal;

/// <param name="Late">A warranty claim open longer than <see cref="JobOrder.RepairDays"/> days.</param>
public sealed record PortalJobRow(Guid Id, string StoreName, string Number, string Kind, string CustomerName, string ItemName, string? Serial, string Status,
    string? SentTo, DateTimeOffset OpenedAt, int AgeDays, bool Late, bool Ready);

public sealed record PortalLenderRow(string Lender, int Sales, decimal Owed, decimal Fees, DateTimeOffset Oldest);

public sealed record PortalDepositRow(string StoreName, string Number, string CustomerName, string Items, DateOnly Date, bool Overdue, decimal Held, decimal ToPay);

/// <param name="Problem">"Sold twice", "Sold in two branches" or "Sold without being scanned in".</param>
public sealed record PortalSerialRow(string StoreName, string Sku, string ProductName, string Serial, string State, string? SaleNumber, DateTimeOffset? SoldAt,
    string? Problem, string? Supplier, string? Warranty, IReadOnlyList<string> Steps);

public sealed record PortalGadgetsView(IReadOnlyList<PortalSalespersonTotal> Salespeople, IReadOnlyList<PortalJobRow> Jobs,
    IReadOnlyList<PortalLenderRow> Lenders, IReadOnlyList<PortalDepositRow> Deposits, IReadOnlyList<PortalSerialRow> ToCheck,
    IReadOnlyList<PortalSerialRow>? Found);

/// <summary>Computers and gadgets on the portal (docs/SPRINT-14.md §7), worked out from the uploaded steps with the devices' own rules.</summary>
public static class PortalGadgets
{
    /// <summary>Records nobody touched for this long are left out.</summary>
    public static readonly TimeSpan LookBack = TimeSpan.FromDays(730);

    public const int MaxSuspects = 200;

    /// <summary>The typed serial as it is stored, or null when there is nothing to look for.</summary>
    public static string? Code(string? serial)
    {
        try
        {
            return string.IsNullOrWhiteSpace(serial) ? null : UnitSerial.Normalize(serial);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    public static PortalGadgetsView Fold(IReadOnlyList<PortalStoreEvent> log, IReadOnlyList<PortalSalespersonTotal> salespeople,
        IReadOnlyList<CloudSerialEntry> suspects, Guid? storeId, IReadOnlyList<CloudSerialEntry>? found, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(suspects);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var jobs = new List<PortalJobRow>();
        var installments = new List<Installment>();
        var deposits = new List<PortalDepositRow>();
        foreach (var group in log.GroupBy(e => (e.Kind, e.AggregateId)))
        {
            var store = group.First().StoreName;
            switch (group.Key.Kind)
            {
                case GadgetEvents.Job:
                    var steps = group.Select(Read<JobPayload>).ToList();
                    var job = steps[0].ToJob();
                    steps.ForEach(s => job.Apply(s.ToEntry()));
                    if (job.IsOpen || job.UnitOpen)
                    {
                        var age = job.AgeInDays(now);
                        jobs.Add(new PortalJobRow(job.Id, store, job.Number, job.Kind == JobKind.Claim ? "Claim" : "Repair", job.CustomerName, job.ItemName,
                            job.Serial is { } s ? GadgetSales.Split(s).Display : null,
                            job.UnitOpen ? "Swapped, bad unit to settle" : JobOrder.StatusName(job.Status), job.SentTo, job.OpenedAt, age,
                            job is { Kind: JobKind.Claim, IsOpen: true } && age > JobOrder.RepairDays, job.Status == JobStatus.Ready));
                    }

                    break;
                case GadgetEvents.Installment:
                    var parts = group.Select(Read<InstallmentPayload>).ToList();
                    var installment = parts[0].ToInstallment();
                    foreach (var entry in parts.Select(p => p.ToEntry()).OfType<InstallmentEntry>())
                    {
                        installment.Apply(entry);
                    }

                    installments.Add(installment);
                    break;
                case GadgetEvents.Reservation:
                    var records = group.Select(Read<ReservationPayload>).ToList();
                    var reservation = records[0].ToReservation();
                    records.ForEach(r => reservation.Apply(r.ToEntry()));
                    if (reservation.Status == ReservationStatus.Open)
                    {
                        deposits.Add(new PortalDepositRow(store, reservation.Number, reservation.CustomerName, string.Join(", ", reservation.Lines.Select(l => l.Name)),
                            reservation.Date, reservation.Date < today, reservation.Balance.Amount, reservation.ToPay));
                    }

                    break;
            }
        }

        var lenders = installments.Where(i => i.Balance > Money.Zero).GroupBy(i => i.Lender, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PortalLenderRow(g.Key, g.Count(), g.Sum(i => i.Balance.Amount), g.Sum(i => i.Fees.Amount), g.Min(i => i.SoldAt)))
            .OrderByDescending(l => l.Owed).ToList();
        return new PortalGadgetsView(salespeople, jobs.OrderByDescending(j => j.Late).ThenBy(j => j.OpenedAt).ToList(), lenders,
            deposits.OrderBy(d => d.Date).ToList(), Serials(suspects, today).Where(x => x.Row.Problem is not null && (storeId is null || x.BranchId == storeId))
                .Select(x => x.Row).ToList(), found is null ? null : Serials(found, today).Select(x => x.Row).ToList());
    }

    private static List<(Guid BranchId, PortalSerialRow Row)> Serials(IReadOnlyList<CloudSerialEntry> entries, DateOnly today)
    {
        var units = GadgetSyncHandler.Units(entries).ToList();
        var twoStores = units.Where(u => u.Unit.State is SerialState.Sold or SerialState.InService && u.Unit.SaleId is not null)
            .GroupBy(u => (u.Unit.ProductId, u.Unit.Serial)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return units.OrderByDescending(u => u.Unit.UpdatedAt).Select(u => (u.BranchId, new PortalSerialRow(u.StoreName, u.Unit.Sku, u.Unit.ProductName,
            u.Unit.UnitSerial.Display, SerialUnit.StateName(u.Unit.State), u.Unit.SaleNumber, u.Unit.SoldAt,
            twoStores.Contains((u.Unit.ProductId, u.Unit.Serial)) && u.Unit.SaleId is not null ? "Sold in two branches"
            : u.Unit.SoldTwice ? "Sold twice" : u.Unit.NeedsCheck ? "Sold without being scanned in" : null,
            u.Unit.SupplierName, u.Unit.Warranty?.StateOn(today),
            u.Unit.Entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).Select(e => string.Join(", ", new[] { SerialUnit.EntryName(e.Type), e.DocumentNumber, e.Party }
                .Where(x => x is not null))).ToList()))).ToList();
    }

    /// <summary>What the owner should look at, for the dashboard.</summary>
    public static IEnumerable<PortalAttention> Attention(PortalGadgetsView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        const string link = "/reports?tab=gadgets";
        foreach (var j in view.Jobs.Where(j => j.Late))
        {
            yield return new("claim", $"Claim {j.Number} ({j.ItemName}, {j.StoreName}) is open for {j.AgeDays} days. A warranty repair should take at most {JobOrder.RepairDays}.", link);
        }

        foreach (var s in view.ToCheck.Where(s => s.Problem?.StartsWith("Sold twice", StringComparison.Ordinal) == true
            || s.Problem?.StartsWith("Sold in", StringComparison.Ordinal) == true).DistinctBy(s => (s.Sku, s.Serial)))
        {
            yield return new("serial", $"{s.ProductName} with serial {s.Serial}: {s.Problem!.ToLowerInvariant()}. Check which unit each customer has.", link);
        }
    }

    private static T Read<T>(PortalStoreEvent e) => JsonSerializer.Deserialize<T>(e.PayloadJson, GadgetEvents.Json)!;
}
