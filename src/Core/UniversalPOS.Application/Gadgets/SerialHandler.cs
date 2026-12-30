using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

public sealed record SerialStepView(DateTimeOffset LocalTime, string What, string? Number, string? Party, string? Note, string? UserName);

/// <param name="Notice">"Sold without being scanned in", "Sold twice", or null.</param>
/// <param name="CanClaim">Sold here, so a claim can be opened from it.</param>
public sealed record SerialUnitView(Guid Id, Guid ProductId, string Sku, string ProductName, string Serial, SerialState State, string StateText,
    string? SupplierName, string? SaleNumber, DateTimeOffset? SoldAtLocal, string? CustomerName, string? WarrantyText, bool WarrantyCovers, string? Notice,
    IReadOnlyList<SerialStepView> Steps)
{
    public bool CanClaim => State == SerialState.Sold;
}

/// <summary>A product whose units with serial numbers don't add up to its stock.</summary>
public sealed record SerialGap(Guid ProductId, string Sku, string Name, decimal OnHand, int WithSerial);

public sealed record RegisterSerialsCommand(Guid ProductId, IReadOnlyList<string> Serials, Guid? ApprovalId = null);

public sealed record TakeOutSerialCommand(Guid UnitId, string Reason, Guid? ApprovalId = null);

public sealed record CheckSerialCommand(Guid UnitId, string? Note = null, Guid? ApprovalId = null);

/// <summary>The Serial numbers screen (docs/SPRINT-14.md §1): look up, list, add by hand, and check units sold without a scan.</summary>
public sealed class SerialHandler(
    IAuthorizationService authorization,
    ISerialRepository serials,
    SerialLedger ledger,
    IStockRepository stock,
    IProductRepository products,
    GadgetSupport support,
    ICloudGadgetApi cloud,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog)
{
    /// <summary>A unit by its serial or second IMEI, in this store.</summary>
    public async Task<IReadOnlyList<SerialUnitView>> FindAsync(string serial, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var units = await serials.FindAsync(actor.BranchId, Rule(() => UnitSerial.Normalize(serial)), cancellationToken);
        return await ViewsAsync(actor, units, cancellationToken);
    }

    /// <summary>The same serial in every store of the business; needs internet.</summary>
    public async Task<IReadOnlyList<SerialLookupUnit>> FindOnlineAsync(string serial, CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var code = Rule(() => UnitSerial.Normalize(serial));
        try
        {
            return (await cloud.FindSerialAsync(code, cancellationToken)).Units;
        }
        catch (Devices.CloudRequestException ex)
        {
            throw new ValidationException(ex.StatusCode == 404 ? "The server is older than this app and can't look up serial numbers yet."
                : "Other stores can be searched only with internet. Accept the paper receipt or warranty card for now. " + ex.Message, ex);
        }
    }

    public async Task<IReadOnlyList<SerialUnitView>> ListAsync(string? text, SerialState? state = null, bool toCheck = false, int take = 100,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return await ViewsAsync(actor, await serials.ListAsync(new SerialQuery(actor.BranchId, text, state, null, toCheck, Math.Clamp(take, 1, 500)),
            cancellationToken), cancellationToken);
    }

    /// <summary>In-stock serials of a product, for picking instead of scanning.</summary>
    public async Task<IReadOnlyList<string>> InStockAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return (await serials.ListAsync(new SerialQuery(actor.BranchId, null, SerialState.InStock, productId, false, 200), cancellationToken))
            .Select(u => u.UnitSerial.Text).ToList();
    }

    /// <summary>Products with serial numbers whose list and stock differ: units never scanned in, or stock counted wrong.</summary>
    public async Task<IReadOnlyList<SerialGap>> GapsAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        return await GapsAsync(actor, cancellationToken);
    }

    internal async Task<IReadOnlyList<SerialGap>> GapsAsync(Actor actor, CancellationToken ct)
    {
        var counts = await serials.CountInStockAsync(actor.BranchId, ct);
        var tracked = (await products.ListAllAsync(actor.TenantId, ct)).Where(p => p.SerialTracking != SerialTracking.None).ToList();
        var balances = (await stock.ListBalancesAsync(actor.BranchId, null, ct)).GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => g.Sum(b => b.OnHand.Value));
        return tracked.Select(p => new SerialGap(p.Id, p.Sku, p.Name, balances.GetValueOrDefault(p.Id), counts.GetValueOrDefault(p.Id)))
            .Where(g => g.OnHand != g.WithSerial).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Adds units that are already in stock. Stock itself does not change.</summary>
    public async Task<int> RegisterAsync(RegisterSerialsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SerialsManage, command.ApprovalId, cancellationToken);
        await support.EnsureOnAsync(actor.TenantId, cancellationToken);
        var product = await support.ProductAsync(actor, command.ProductId, cancellationToken);
        if (product.SerialTracking == SerialTracking.None)
        {
            throw new ValidationException($"{product.Name} is not set up with serial numbers. Turn them on in the product.");
        }

        var units = await ledger.ReadAsync(actor.BranchId, product.Id, product.Name, product.SerialTracking, command.Serials, cancellationToken);
        if (units.Count == 0)
        {
            throw new ValidationException("Scan or type the serial numbers.");
        }

        await ledger.EnsureNotHereAsync(actor.BranchId, product.Id, product.Name, units, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await ledger.RecordAsync(actor, support.Now, units.Select(u => new SerialChange(product.Id, product.Sku, product.Name, u,
                SerialEntryType.Registered)).ToList(), ct);
            await auditLog.AppendAsync(Audit(actor, "serials.registered", "product", product.Id, new { product.Sku, serials = units.Select(u => u.Text) }), ct);
        }, cancellationToken);
        return units.Count;
    }

    /// <summary>Takes a serial off the in-stock list (typed wrong, or no longer here). Stock itself does not change.</summary>
    public async Task TakeOutAsync(TakeOutSerialCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason.");
        }

        var actor = await authorization.EnsureAsync(Permissions.SerialsManage, command.ApprovalId, cancellationToken);
        var unit = await LoadAsync(actor, command.UnitId, cancellationToken);
        if (unit.State != SerialState.InStock)
        {
            throw new ValidationException($"{unit.UnitSerial.Display} is {SerialLedger.Where(unit)}.");
        }

        await WriteAsync(actor, unit, SerialEntryType.Removed, command.Reason, "serials.taken_out", cancellationToken);
    }

    public async Task CheckAsync(CheckSerialCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SerialsManage, command.ApprovalId, cancellationToken);
        var unit = await LoadAsync(actor, command.UnitId, cancellationToken);
        await WriteAsync(actor, unit, SerialEntryType.Checked, command.Note, "serials.checked", cancellationToken);
    }

    private Task WriteAsync(Actor actor, SerialUnit unit, SerialEntryType type, string? note, string action, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            await ledger.RecordAsync(actor, support.Now, [SerialChange.For(unit, type, note: note?.Trim())], ct);
            await auditLog.AppendAsync(Audit(actor, action, "serial", unit.Id, new { unit.Sku, serial = unit.UnitSerial.Text, note }), ct);
        }, cancellationToken);

    private async Task<SerialUnit> LoadAsync(Actor actor, Guid id, CancellationToken ct) =>
        await serials.GetAsync(id, ct) is { } unit && unit.TenantId == actor.TenantId && unit.BranchId == actor.BranchId
            ? unit
            : throw new ValidationException("Serial number not found.");

    private async Task<IReadOnlyList<SerialUnitView>> ViewsAsync(Actor actor, IReadOnlyList<SerialUnit> units, CancellationToken ct)
    {
        var place = await support.PlaceAsync(actor, ct);
        return units.Select(u => new SerialUnitView(u.Id, u.ProductId, u.Sku, u.ProductName, u.UnitSerial.Display, u.State, SerialUnit.StateName(u.State),
            u.SupplierName, u.SaleNumber, u.SoldAt is { } at ? place.Local(at) : null, u.CustomerName, u.Warranty?.StateOn(place.Today),
            u.Warranty?.CoversOn(place.Today) == true, u.SoldTwice ? "Sold twice" : u.NeedsCheck ? "Sold without being scanned in" : null,
            u.Entries.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Select(e => new SerialStepView(place.Local(e.OccurredAt),
                SerialUnit.EntryName(e.Type), e.DocumentNumber, e.Party, e.Note, e.UserName)).ToList())).ToList();
    }
}
