using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Portal;

/// <param name="Lines">Newest first, of every branch.</param>
/// <param name="More">Older lines are left out.</param>
public sealed record PortalPayablesView(IReadOnlyList<PortalStore> Stores, IReadOnlyDictionary<Guid, decimal> Balances, IReadOnlyList<PortalSupplierLine> Lines, bool More);

/// <param name="Id">Made with the form: sending it twice pays once.</param>
public sealed record PortalSupplierPayment(Guid Id, Guid StoreId, Guid SupplierId, decimal Amount, string? Note);

/// <summary>
/// What each branch owes its suppliers, written on the portal (docs/SPRINT-29.md). The lines are the same as a counter's own (PurchasingPoster,
/// SupplierHandler). Money out of a counter's drawer is recorded on that counter, so its cash count stays right.
/// </summary>
public sealed class PortalPayablesHandler(IPortalSupplierStore ledger, IPortalCatalogStore catalog, IPortalQueries queries, IPortalAuditLog audit, IClock clock,
    IAccountStore accounts)
{
    public const int LinesShown = 30;
    private const decimal MaxAmount = 99_999_999m;

    public async Task<PortalPayablesView> ViewAsync(PortalActor actor, Guid supplierId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var lines = await ledger.LinesAsync(actor.TenantId, supplierId, LinesShown + 1, ct);
        return new PortalPayablesView(await queries.StoresAsync(actor.TenantId, ct),
            (await catalog.BalancesAsync(actor.TenantId, "supplier", supplierId, ct)).ToDictionary(b => b.StoreId, b => b.Balance),
            lines.Take(LinesShown).ToList(), lines.Count > LinesShown);
    }

    public Task<IReadOnlyList<PortalSupplierLine>> OfDocumentAsync(PortalActor actor, Guid documentId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return ledger.OfDocumentAsync(actor.TenantId, documentId, ct);
    }

    /// <returns>The payment's number.</returns>
    public async Task<string> PayAsync(PortalActor actor, PortalSupplierPayment input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, input.StoreId, ct);
        var supplier = await catalog.MasterAsync(actor.TenantId, "supplier", input.SupplierId, ct) ?? throw new PortalNotFoundException("This supplier is not in your business.");
        if (input.Id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and retry.");
        }

        CheckAmount(input.Amount);
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (note?.Length > 200)
        {
            throw new PortalCatalogException("The note can have at most 200 characters.");
        }

        var posted = await ledger.PostAsync(actor.TenantId, store.Id, actor.UserId,
            new PortalSupplierLinePost(input.Id, input.SupplierId, nameof(SupplierTransactionType.Payment), -input.Amount, null, note), clock.UtcNow, ct);
        return await DoneAsync(actor, posted, "supplier.paid", $"{store.Code} {posted.Number}: {Code(supplier)} {Num(input.Amount)}", ct);
    }

    /// <summary>For a payment entered by mistake. The payment stays on record with the opposite line next to it.</summary>
    public async Task<string> TakeBackAsync(PortalActor actor, Guid supplierId, Guid lineId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var line = await ledger.LineAsync(actor.TenantId, lineId, ct);
        if (line is null || line.SupplierId != supplierId || line.Type != nameof(SupplierTransactionType.Payment))
        {
            throw new PortalNotFoundException("This payment is not in your business.");
        }

        if (!line.OnPortal)
        {
            throw new PortalCatalogException("This payment was made on a counter. Void it there.");
        }

        var store = await StoreAsync(actor, line.StoreId, ct);
        var posted = await ledger.PostAsync(actor.TenantId, line.StoreId, actor.UserId, new PortalSupplierLinePost(Guid.CreateVersion7(), supplierId,
            nameof(SupplierTransactionType.PaymentReversal), -line.Amount, null, null, line.Id), clock.UtcNow, ct);
        return await DoneAsync(actor, posted, "supplier.payment_voided", $"{store.Code} {posted.Number}: {Num(-line.Amount)}", ct);
    }

    /// <summary>What a delivery writes in the supplier's account: all of it, and what was paid at once.</summary>
    /// <param name="input">With the quantities worked out.</param>
    internal async Task<IReadOnlyList<PortalSupplierLinePost>> OwedAsync(PortalActor actor, PortalStore store, PortalDelivery input, CancellationToken ct)
    {
        if (input.Paid == PortalDeliveryPaid.InFull)
        {
            return [];
        }

        if (!Enum.IsDefined(input.Paid))
        {
            throw new PortalCatalogException("Choose if the delivery is paid.");
        }

        var name = input.Supplier?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw new PortalCatalogException("Choose the supplier, so what you owe can be recorded.");
        }

        var (supplier, terms) = (await catalog.MasterAsync(actor.TenantId, "supplier", ct)).Select(Read)
            .Where(s => string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase)).OrderBy(s => !s.Active).Select(s => ((Guid?)s.Id, s.Terms)).FirstOrDefault();
        if (supplier is not { } id)
        {
            throw new PortalCatalogException($"{name} is not one of your suppliers yet. Add it under Suppliers first, so what you owe can be recorded.");
        }

        var total = input.Lines.Sum(l => decimal.Round((l.Quantity ?? 0) * l.UnitCost, 2, MidpointRounding.AwayFromZero));
        if (total <= 0)
        {
            throw new PortalCatalogException("Type the costs, so what you owe can be recorded.");
        }

        var today = StoreTime.Day(clock.UtcNow, StoreTime.Zone(store.TimeZone));
        if (input.DueDate is { } typed && (typed < today.AddYears(-1) || typed > today.AddYears(2)))
        {
            throw new PortalCatalogException("Check the due date.");
        }

        var lines = new List<PortalSupplierLinePost>
        {
            new(Guid.CreateVersion7(), id, nameof(SupplierTransactionType.Delivery), total, input.DueDate ?? (terms is { } days ? today.AddDays(days) : null), null),
        };
        if (input.Paid == PortalDeliveryPaid.Partly)
        {
            var paid = input.PaidAmount ?? throw new PortalCatalogException("Type how much you paid already.");
            CheckAmount(paid);
            if (paid >= total)
            {
                throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                    $"The delivery is ₱{total:#,0.00} in all, so ₱{paid:#,0.00} is not a part of it. Choose \"Paid in full\" or correct the amount."));
            }

            lines.Add(new(Guid.CreateVersion7(), id, nameof(SupplierTransactionType.Payment), -paid, null, null));
        }

        return lines;
    }

    /// <summary>Cancelling a delivery takes its debt back. What was paid stays, as an advance, as on a counter.</summary>
    internal async Task<IReadOnlyList<PortalSupplierLinePost>> TakenBackAsync(PortalActor actor, PortalStockDocument delivery, CancellationToken ct) =>
        (await ledger.OfDocumentAsync(actor.TenantId, delivery.Id, ct)).Where(l => l.Type == nameof(SupplierTransactionType.Delivery))
            .Select(l => new PortalSupplierLinePost(Guid.CreateVersion7(), l.SupplierId, nameof(SupplierTransactionType.DeliveryReversal), -l.Amount, null, null, l.Id)).ToList();

    private async Task<string> DoneAsync(PortalActor actor, PortalStockPosted posted, string action, string told, CancellationToken ct)
    {
        if (posted.Problem is { } problem)
        {
            throw new PortalCatalogException(problem);
        }

        if (!posted.AlreadyPosted)
        {
            await audit.WriteAsync(actor.TenantId, actor.UserId, action, told, ct);
        }

        return posted.Number!;
    }

    private async Task<PortalStore> StoreAsync(PortalActor actor, Guid storeId, CancellationToken ct) =>
        (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == storeId) ?? throw new PortalNotFoundException("That branch is not in your business.");

    private static void CheckAmount(decimal amount)
    {
        if (amount is <= 0 or > MaxAmount || decimal.Round(amount, 2) != amount)
        {
            throw new PortalCatalogException("Type the amount paid in pesos and centavos, above zero.");
        }
    }

    private static (Guid Id, string? Name, int? Terms, bool Active) Read(PortalMasterRecord r)
    {
        using var doc = JsonDocument.Parse(r.PayloadJson);
        var p = doc.RootElement;
        return (r.Id, p.TryGetProperty("name", out var n) ? n.GetString() : null,
            p.TryGetProperty("termsDays", out var t) && t.ValueKind == JsonValueKind.Number && t.GetInt32() > 0 ? t.GetInt32() : null,
            !p.TryGetProperty("status", out var s) || s.GetString() != "Inactive");
    }

    private static string Code(PortalMasterRecord r)
    {
        using var doc = JsonDocument.Parse(r.PayloadJson);
        return doc.RootElement.TryGetProperty("code", out var c) ? c.GetString() ?? "?" : "?";
    }

    private static string Num(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
