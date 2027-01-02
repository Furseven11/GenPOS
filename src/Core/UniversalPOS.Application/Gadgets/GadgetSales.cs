using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

/// <summary>What a sale closes or creates besides itself.</summary>
internal sealed record GadgetPlan(PricingResult Priced, IReadOnlyList<TenderInput> Tenders, decimal Deposit = 0, InstallmentInput? Lender = null)
{
    public Quotation? Quotation => Priced.Gadgets?.Quotation;

    public Reservation? Reservation => Priced.Gadgets?.Reservation;

    public JobOrder? Job => Priced.Gadgets?.Job;
}

/// <param name="Units">The units coming back, by sale line.</param>
internal sealed record GadgetReturnPlan(IReadOnlyList<(SerialUnit Unit, bool Restock)> Units, Installment? Installment);

/// <summary>
/// The part of selling, voiding and returning that belongs to Computers and gadgets (docs/SPRINT-14.md): serials, the quotation,
/// reservation or repair a sale closes, the deposit it uses and what a lender owes. Checks run before the sale's unit of work;
/// the records are written inside it, so a sale and all of these are saved together or not at all.
/// </summary>
public sealed class GadgetSales(SerialLedger ledger, ISerialRepository serials, IGadgetRepository gadgets, IBusinessSettingsStore settings,
    IUserRepository users, IOutboxWriter outbox, IIdGenerator ids)
{
    internal async Task<GadgetPlan> PrepareAsync(Actor actor, CompleteSaleCommand command, PricingResult priced, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command.Tenders);
        var drafts = priced.Drafts.ToList();
        var used = new HashSet<(Guid, string)>();
        for (var i = 0; i < priced.Cart.Lines.Count; i++)
        {
            var line = priced.Cart.Lines[i];
            if (line.SerialKind == SerialTracking.None)
            {
                continue;
            }

            var units = await ledger.ReadAsync(actor.BranchId, line.ProductId, line.Name, line.SerialKind, line.Serials, ct);
            SerialLedger.CheckCount(line.Name, units.Count, line.QuantityInBase, exact: true);
            await ledger.EnsureCanLeaveAsync(actor.BranchId, line.ProductId, line.Name, units, command.Cart.ReservationId, ct);
            if (units.FirstOrDefault(u => !used.Add((line.ProductId, u.First))) is { } twice)
            {
                throw new ValidationException($"{line.Name}: {twice.Display} is on two lines.");
            }

            // A line in bundles is sold as more than one (docs/SPRINT-50.md): each takes as many of the serials as it has units.
            var (start, count) = priced.Spans[i];
            var given = 0;
            for (var j = start; j < start + count; j++)
            {
                var take = (int)drafts[j].QuantityInBase.Value;
                var texts = units.Skip(given).Take(take).Select(u => u.Text).ToList();
                drafts[j] = drafts[j] with { Gadget = (drafts[j].Gadget ?? new SaleLineGadget()) with { Serials = texts } };
                given += take;
            }
        }

        priced = priced with { Drafts = drafts };
        if (priced.Gadgets is { On: true } && command.Cart.SalespersonId is null && drafts.Any(d => d.Gadget?.SalespersonId is null)
            && (await settings.GetAsync<GadgetSettings>(actor.TenantId, GadgetSettings.Key, ct))?.AskSalesperson == true)
        {
            throw new ValidationException("Choose who sold the items.");
        }

        var deposit = Deposit(command.Tenders, priced);
        return Lender(command.Tenders, priced) with { Priced = priced, Deposit = deposit };
    }

    private static decimal Deposit(IReadOnlyList<TenderInput> tenders, PricingResult priced)
    {
        var paid = tenders.Where(t => Is(t, PaymentMethodSetting.DepositCode)).Sum(t => t.Amount);
        if (priced.Gadgets?.Reservation is not { } reservation)
        {
            return paid == 0 ? 0 : throw new ValidationException("A deposit can only be used when its reservation is picked up.");
        }

        var held = reservation.Balance.Amount;
        if (held > priced.Cart.Total)
        {
            throw new ValidationException(
                $"The deposit (₱{held:#,##0.00}) is more than the total. Give back ₱{held - priced.Cart.Total:#,##0.00} on the reservation first.");
        }

        return paid == held ? paid : throw new ValidationException($"Use the whole deposit of ₱{held:#,##0.00} for this pick-up.");
    }

    private static GadgetPlan Lender(IReadOnlyList<TenderInput> tenders, PricingResult priced)
    {
        var index = tenders.ToList().FindIndex(t => Is(t, PaymentMethodSetting.InstallmentCode) && t.Amount != 0);
        if (index < 0)
        {
            return new GadgetPlan(priced, tenders);
        }

        if (tenders.Count(t => Is(t, PaymentMethodSetting.InstallmentCode)) > 1)
        {
            throw new ValidationException("Use one bank or lender in a sale.");
        }

        if (priced.Gadgets is not { On: true })
        {
            throw new ValidationException("Installments need Computers and gadgets switched on.");
        }

        if (tenders[index].Installment is not { } input || string.IsNullOrWhiteSpace(input.Lender) || string.IsNullOrWhiteSpace(input.ApprovalCode))
        {
            throw new ValidationException("Choose the bank or lender and enter its approval code.");
        }

        input = new InstallmentInput(input.Lender.Trim(), Rule(() => Installment.CheckMonths(input.Months)), input.ApprovalCode.Trim());
        if (input.Lender.Length > 60 || input.ApprovalCode.Length > 40)
        {
            throw new ValidationException("The lender's name or approval code is too long.");
        }

        var changed = tenders.ToList();
        changed[index] = changed[index] with { Reference = Installment.Describe(input.Lender, input.Months, input.ApprovalCode) };
        return new GadgetPlan(priced, changed, 0, input);
    }

    /// <summary>Inside the sale's unit of work.</summary>
    internal async Task RecordSaleAsync(Actor actor, GadgetPlan plan, Sale sale, DateTimeOffset now, CancellationToken ct)
    {
        // The customer may only be named on the reservation, quotation or repair.
        var customer = sale.CustomerName ?? plan.Reservation?.CustomerName ?? plan.Quotation?.CustomerName ?? plan.Job?.CustomerName;
        var changes = sale.Lines.SelectMany(l => l.Serials.Select(s => new SerialChange(l.ProductId, l.Sku, l.Name, Split(s), SerialEntryType.Sold, sale.Id,
            sale.Number, customer, Warranty: l.Warranty))).ToList();
        if (plan.Reservation is { } reservation)
        {
            var sold = changes.Select(c => (c.ProductId, c.Serial.First)).ToHashSet();
            changes.AddRange(Units(reservation).Where(u => !sold.Contains((u.ProductId, u.Serial.First)))
                .Select(u => u with { Type = SerialEntryType.Freed }));
            await AddAsync(actor, reservation, ReservationEntryType.PickedUp, plan.Deposit, now, ct, sale.Id, sale.Number);
        }

        await ledger.RecordAsync(actor, now, changes, ct);
        if (plan.Quotation is { IsPackage: false } quotation)
        {
            Rule(() => quotation.MarkSold(sale.Id, sale.Number, now));
            await SendAsync(quotation, ct);
        }

        if (plan.Job is { } job)
        {
            await AddAsync(actor, job, JobEntryType.Released, now, ct, saleId: sale.Id, saleNumber: sale.Number);
            await UnitAsync(actor, job, SerialEntryType.HandedBack, now, ct);
        }

        if (plan.Lender is { } lender)
        {
            var amount = sale.Payments.First(p => p.MethodCode == PaymentMethodSetting.InstallmentCode).Amount;
            var installment = Rule(() => new Installment(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, sale.Id, sale.Number, lender.Lender,
                lender.Months, lender.ApprovalCode, amount, customer, now));
            gadgets.Add(installment);
            await outbox.EnqueueAsync(GadgetEvents.Installment, "installment", installment.Id, InstallmentPayload.From(installment, null), ct);
        }
    }

    /// <summary>A void puts everything back, so it is refused once a unit of the sale is in a claim or was swapped.</summary>
    internal async Task EnsureCanVoidAsync(Actor actor, Sale sale, CancellationToken ct)
    {
        foreach (var line in sale.Lines)
        {
            foreach (var serial in line.Serials.Select(Split))
            {
                if (await ledger.UnitAsync(actor.BranchId, line.ProductId, serial, ct) is { SoldTwice: false } unit
                    && !(unit.State == SerialState.Sold && unit.SaleId == sale.Id))
                {
                    throw new ValidationException($"{line.Name} {serial.Display} is {SerialLedger.Where(unit)}, so this sale can't be voided. Use Return items.");
                }
            }
        }
    }

    /// <summary>Inside the void's unit of work: the units come back, and what the sale closed is open again.</summary>
    internal async Task RecordVoidAsync(Actor actor, Sale sale, string voidNumber, DateTimeOffset now, CancellationToken ct)
    {
        var changes = sale.Lines.SelectMany(l => l.Serials.Select(s => new SerialChange(l.ProductId, l.Sku, l.Name, Split(s), SerialEntryType.SaleVoided,
            sale.Id, voidNumber, sale.CustomerName))).ToList();
        if (await gadgets.GetReservationBySaleAsync(sale.Id, ct) is { } reservation)
        {
            var used = reservation.Entries.Where(e => e.Type == ReservationEntryType.PickedUp && e.SaleId == sale.Id).Sum(e => e.Amount.Amount);
            await AddAsync(actor, reservation, ReservationEntryType.PickUpVoided, used, now, ct, sale.Id, voidNumber);
            changes.AddRange(Units(reservation));
        }

        await ledger.RecordAsync(actor, now, changes, ct);
        if (await gadgets.GetQuotationBySaleAsync(sale.Id, ct) is { } quotation)
        {
            quotation.Reopen(now);
            await SendAsync(quotation, ct);
        }

        if (await gadgets.GetJobByBillAsync(sale.Id, ct) is { } job)
        {
            await AddAsync(actor, job, JobEntryType.BillVoided, now, ct, note: voidNumber);
            await UnitAsync(actor, job, SerialEntryType.TakenIn, now, ct);
        }

        if (await gadgets.GetInstallmentBySaleAsync(sale.Id, ct) is { } installment && installment.Balance > Money.Zero)
        {
            await ReduceAsync(actor, installment, installment.Balance, $"Sale voided ({voidNumber})", now, ct);
        }
    }

    /// <summary>The units of a sale line that can still come back, a swapped unit's replacement included.</summary>
    internal async Task<ILookup<Guid, SerialUnit>> WithCustomerAsync(Actor actor, Guid saleId, CancellationToken ct) =>
        (await serials.ListBySaleAsync(actor.BranchId, saleId, ct)).Where(u => u.State == SerialState.Sold).ToLookup(u => u.ProductId);

    internal async Task<GadgetReturnPlan> PrepareReturnAsync(Actor actor, Sale sale, IReadOnlyList<ReturnLineInput> lines, string methodCode, decimal refund,
        CancellationToken ct)
    {
        var withCustomer = await WithCustomerAsync(actor, sale.Id, ct);
        var chosen = new List<(SerialUnit, bool)>();
        var taken = new HashSet<Guid>();
        foreach (var input in lines)
        {
            var line = sale.Lines.First(l => l.LineNumber == input.LineNumber);
            var here = withCustomer[line.ProductId].Where(u => !taken.Contains(u.Id)).ToList();
            if (here.Count == 0)
            {
                continue;
            }

            var count = (int)Math.Min(here.Count, input.Quantity * line.QuantityInBase.Value / line.Quantity.Value);
            var given = (input.Serials ?? []).Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
            var units = given.Count == 0 && count == here.Count ? here
                : given.Select(s => here.FirstOrDefault(u => u.Serial == s || u.Serial2 == s || u.UnitSerial.Text == s || u.UnitSerial.Display == s)
                                    ?? throw new ValidationException($"{line.Name} {s} is not a unit of this sale.")).ToList();
            if (units.Count != count)
            {
                throw new ValidationException($"{line.Name}: choose the serial number of each unit that comes back ({count}).");
            }

            units.ForEach(u => taken.Add(u.Id));
            chosen.AddRange(units.Select(u => (u, input.Restock)));
        }

        Installment? installment = null;
        if (methodCode == PaymentMethodSetting.InstallmentCode)
        {
            installment = await gadgets.GetInstallmentBySaleAsync(sale.Id, ct) ?? throw new ValidationException("This sale has no installment to reduce.");
            if (refund > installment.Balance.Amount)
            {
                throw new ValidationException(
                    $"{installment.Lender} owes only ₱{installment.Balance.Amount:#,##0.00} for this sale; refund the rest another way.");
            }
        }

        return new GadgetReturnPlan(chosen, installment);
    }

    internal async Task RecordReturnAsync(Actor actor, GadgetReturnPlan plan, SaleReturn saleReturn, string number, DateTimeOffset now, CancellationToken ct)
    {
        await ledger.RecordAsync(actor, now, plan.Units.Select(u => SerialChange.For(u.Unit, u.Restock ? SerialEntryType.Returned : SerialEntryType.ReturnedDamaged,
            saleReturn.Id, number, u.Unit.CustomerName, saleReturn.Reason)).ToList(), ct);
        if (plan.Installment is { } installment)
        {
            await ReduceAsync(actor, installment, saleReturn.Total, $"Items returned ({number})", now, ct);
        }
    }

    private async Task ReduceAsync(Actor actor, Installment installment, Money amount, string note, DateTimeOffset now, CancellationToken ct)
    {
        var entry = Rule(() => new InstallmentEntry(ids.NewId(), InstallmentEntryType.Reduced, actor.DeviceId, actor.UserId, null, now, amount, note: note));
        await AddAsync(installment, entry, ct);
    }

    internal async Task AddAsync(Installment installment, InstallmentEntry entry, CancellationToken ct)
    {
        Rule(() => installment.Check(entry));
        installment.Apply(entry);
        await outbox.EnqueueAsync(GadgetEvents.Installment, "installment", installment.Id, InstallmentPayload.From(installment, entry), ct);
    }

    internal Task SendAsync(Quotation quotation, CancellationToken ct) =>
        outbox.EnqueueAsync(GadgetEvents.Quotation, "quotation", quotation.Id, QuotationPayload.From(quotation), ct);

    internal async Task<ReservationEntry> AddAsync(Actor actor, Reservation reservation, ReservationEntryType type, decimal amount, DateTimeOffset now,
        CancellationToken ct, Guid? saleId = null, string? number = null, PaymentMethodSetting? method = null, string? reference = null, string? note = null,
        DateOnly? date = null)
    {
        var name = (await users.GetAsync(actor.UserId, ct))?.DisplayName;
        var entry = Rule(() => new ReservationEntry(ids.NewId(), type, actor.DeviceId, actor.UserId, name,
            GadgetTime.After(now, reservation.Entries.Select(e => e.OccurredAt)), new Money(amount), method?.Code, method?.Name, reference, number, note, saleId,
            actor.ApprovedBy, date));
        reservation.Apply(entry);
        await outbox.EnqueueAsync(GadgetEvents.Reservation, "reservation", reservation.Id, ReservationPayload.From(reservation, entry), ct);
        return entry;
    }

    internal async Task<JobEntry> AddAsync(Actor actor, JobOrder job, JobEntryType type, DateTimeOffset now, CancellationToken ct, string? note = null,
        string? party = null, Guid? saleId = null, string? saleNumber = null, string? newSerial = null, IEnumerable<AgreedLine>? lines = null)
    {
        var name = (await users.GetAsync(actor.UserId, ct))?.DisplayName;
        var entry = Rule(() => new JobEntry(ids.NewId(), type, actor.DeviceId, actor.UserId, name, GadgetTime.After(now, job.Entries.Select(e => e.OccurredAt)),
            note, party, actor.ApprovedBy, saleId, saleNumber, newSerial, lines));
        job.Apply(entry);
        await outbox.EnqueueAsync(GadgetEvents.Job, "job_order", job.Id, JobPayload.From(job, entry), ct);
        return entry;
    }

    private async Task UnitAsync(Actor actor, JobOrder job, SerialEntryType type, DateTimeOffset now, CancellationToken ct)
    {
        if (UnitOf(job, type) is { } change && await ledger.UnitAsync(actor.BranchId, change.ProductId, change.Serial, ct) is not null)
        {
            await ledger.RecordAsync(actor, now, [change], ct);
        }
    }

    /// <summary>The customer's unit on a job, when its product and serial are known.</summary>
    internal static SerialChange? UnitOf(JobOrder job, SerialEntryType type, string? party = null) =>
        job is { ProductId: { } productId, Serial: { } serial }
            ? new SerialChange(productId, "JOB", job.ItemName, Split(serial), type, job.Id, job.Number, party ?? job.CustomerName)
            : null;

    /// <summary>The units a reservation keeps, as "set aside" records.</summary>
    internal static IEnumerable<SerialChange> Units(Reservation r) =>
        r.Lines.SelectMany(l => (l.Serials ?? []).Select(s => new SerialChange(l.ProductId, l.Sku, l.Name, Split(s), SerialEntryType.SetAside, r.Id, r.Number,
            r.CustomerName)));

    /// <summary>A stored serial back into its parts (it was checked when it was stored).</summary>
    internal static UnitSerial Split(string text)
    {
        var parts = text.Split(UnitSerial.Pair);
        return new UnitSerial(parts[0], parts.Length > 1 ? parts[1] : null);
    }

    private static bool Is(TenderInput tender, string code) => string.Equals(tender.MethodCode, code, StringComparison.OrdinalIgnoreCase);
}
