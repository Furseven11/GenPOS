using System.Globalization;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>What the Computers and gadgets module adds to a cart (docs/SPRINT-14.md §1 to §7).</summary>
/// <param name="On">The module is on: serials are asked and warranties printed.</param>
/// <param name="HeldForOthers">Per product, base units other customers have reserved.</param>
internal sealed record GadgetCart(bool On, DateOnly Today, Quotation? Quotation, Reservation? Reservation, JobOrder? Job, bool PricesHold, string? Note,
    IReadOnlyDictionary<Guid, decimal> HeldForOthers, IReadOnlyDictionary<Guid, Category> Categories, IReadOnlyDictionary<Guid, string> People)
{
    public IReadOnlyList<AgreedLine> Agreed => Quotation?.Lines ?? Reservation?.Lines ?? Job?.Lines ?? [];

    /// <summary>The product's own warranty, or the nearest category's up the tree.</summary>
    public WarrantyTerms? WarrantyOf(Product product)
    {
        if (product.Warranty is { } own)
        {
            return own;
        }

        var next = product.CategoryId;
        for (var i = 0; i < 10 && next is { } id && Categories.TryGetValue(id, out var category); i++)
        {
            if (category.Warranty is { } terms)
            {
                return terms;
            }

            next = category.ParentId;
        }

        return null;
    }
}

public sealed partial class CartPricer
{
    private async Task<GadgetCart> GadgetsAsync(Actor actor, CartInput cart, DateTimeOffset now, CancellationToken ct)
    {
        var none = new Dictionary<Guid, decimal>();
        var on = (await ModulesAsync(actor.TenantId, ct)).Gadgets && cart.OrderType == OrderType.None;
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);
        var today = StoreTime.Day(now, zone);
        if (!on && cart is { QuotationId: null, ReservationId: null, JobOrderId: null, SalespersonId: null } && cart.Lines.All(l => l.SalespersonId is null))
        {
            return new GadgetCart(false, today, null, null, null, false, null, none, new Dictionary<Guid, Category>(), new Dictionary<Guid, string>());
        }

        if (new[] { cart.QuotationId, cart.ReservationId, cart.JobOrderId }.Count(x => x is not null) > 1)
        {
            throw new ValidationException("Sell one quotation, reservation or repair at a time.");
        }

        Quotation? quotation = null;
        Reservation? reservation = null;
        JobOrder? job = null;
        var holds = false;
        string? note = null;
        if (cart.QuotationId is { } qid)
        {
            quotation = await gadgets.GetQuotationAsync(qid, ct);
            if (quotation is null || quotation.TenantId != actor.TenantId || (!quotation.IsPackage && quotation.BranchId != actor.BranchId))
            {
                throw new ValidationException("Quotation not found.");
            }

            if (quotation.Status != QuotationStatus.Open)
            {
                throw new ValidationException($"{quotation.Number} is already {(quotation.Status == QuotationStatus.Sold ? "sold" : "cancelled")}.");
            }

            holds = quotation.PricesHoldOn(today);
            note = quotation.IsPackage ? $"Package {quotation.Title}"
                : holds ? $"{quotation.Number}, prices hold until {WarrantyDates.Day(quotation.ValidUntil ?? today)}"
                : $"{quotation.Number} ended {WarrantyDates.Day(quotation.ValidUntil ?? today)}: today's prices are used";
        }
        else if (cart.ReservationId is { } rid)
        {
            reservation = await gadgets.GetReservationAsync(rid, ct);
            if (reservation is null || reservation.TenantId != actor.TenantId || reservation.BranchId != actor.BranchId)
            {
                throw new ValidationException("Reservation not found.");
            }

            Rule(() =>
            {
                reservation.CheckOpen();
                return true;
            });
            holds = true;
            note = $"{reservation.Number} for {reservation.CustomerName}";
        }
        else if (cart.JobOrderId is { } jid)
        {
            job = await gadgets.GetJobAsync(jid, ct);
            if (job is null || job.TenantId != actor.TenantId || job.BranchId != actor.BranchId)
            {
                throw new ValidationException("Job order not found.");
            }

            Rule(() =>
            {
                job.Check(JobEntryType.Released);
                return true;
            });
            holds = true;
            note = $"{job.Number} for {job.CustomerName}";
        }

        var held = (await gadgets.ListReservationsAsync(actor.BranchId, null, openOnly: true, 500, ct))
            .Where(r => r.HoldsStock && r.Id != reservation?.Id)
            .SelectMany(r => r.Lines).Where(l => l.TracksStock)
            .GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityInBase));
        var people = cart.SalespersonId is null && cart.Lines.All(l => l.SalespersonId is null)
            ? new Dictionary<Guid, string>()
            : (await users.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id, u => u.DisplayName);
        return new GadgetCart(on, today, quotation, reservation, job, holds, note, held,
            on ? (await categories.ListAsync(actor.TenantId, ct)).ToDictionary(c => c.Id) : new Dictionary<Guid, Category>(), people);
    }

    /// <summary>The agreed price of this line, or null when the store's prices apply.</summary>
    private static decimal? AgreedPrice(GadgetCart gadgets, CartInput cart, int index, Product product, Quantity quantity)
    {
        var input = cart.Lines[index];
        if (input.AgreedLine is not { } at)
        {
            return null;
        }

        if (at < 0 || at >= gadgets.Agreed.Count || gadgets.Agreed[at] is not { } line || line.ProductId != product.Id || line.UnitId != input.UnitId)
        {
            throw new ValidationException($"{product.Name} is no longer on the quotation. Open it again.");
        }

        if (cart.Lines.Take(index).Any(l => l.AgreedLine == at))
        {
            throw new ValidationException($"{product.Name} is on the cart twice from the same quotation line.");
        }

        if (!gadgets.PricesHold)
        {
            return null;
        }

        return quantity.Value <= line.Quantity
            ? line.Price
            : throw new ValidationException(string.Create(CultureInfo.InvariantCulture,
                $"{product.Name}: the agreed price is for {line.Quantity:0.###} {line.UnitCode}. Add the rest as a separate item."));
    }

    private static SaleLineGadget? LineGadget(GadgetCart gadgets, CartInput cart, CartLineInput input, Product product)
    {
        var salesperson = input.SalespersonId ?? cart.SalespersonId;
        string? name = null;
        if (salesperson is { } id && !gadgets.People.TryGetValue(id, out name))
        {
            throw new ValidationException("Choose the salesperson again.");
        }

        var warranty = gadgets.On ? gadgets.WarrantyOf(product)?.On(gadgets.Today) : null;
        var serials = gadgets.On && product.SerialTracking != SerialTracking.None && input.Serials is { Count: > 0 } s ? s : null;
        return salesperson is null && warranty is null && serials is null ? null : new SaleLineGadget(serials, warranty, salesperson, name);
    }
}
