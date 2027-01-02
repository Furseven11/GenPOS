using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Inventory;

/// <param name="Left">Base units that may still be on the shelf (an estimate, <see cref="ExpiryEstimate"/>).</param>
/// <param name="DaysLeft">0 = today is the last day; below zero = expired.</param>
public sealed record ExpiryRow(Guid Id, Guid ProductId, string Sku, string Name, string UnitCode, BusinessArea Area, DateOnly ExpiresOn, decimal Left, int DaysLeft)
{
    public bool IsExpired => DaysLeft < 0;
}

/// <param name="WarnDays">The list shows what expires within this many days.</param>
public sealed record ExpiryList(IReadOnlyList<ExpiryRow> Rows, int WarnDays)
{
    public int Expired => Rows.Count(r => r.IsExpired);

    public int Soon => Rows.Count - Expired;
}

/// <param name="Undated">In stock without a date.</param>
public sealed record ItemExpiries(IReadOnlyList<ExpiryRow> Rows, decimal Undated, string UnitCode);

/// <summary>An expired pack of a scanned item may still be on the shelf: the cashier looks at the date before it is sold.</summary>
public sealed record ExpiredOnShelf(string Name, decimal Left, string UnitCode, DateOnly ExpiredOn);

/// <param name="Found">How many were found and leave the stock; zero when none are left.</param>
public sealed record TakeOutExpiryCommand(Guid ExpiryId, decimal Found, Guid? ApprovalId = null);

/// <param name="Quantity">Base units that have this date.</param>
public sealed record AddExpiryCommand(Guid ProductId, decimal Quantity, DateOnly ExpiresOn, Guid? ApprovalId = null, BusinessArea? Area = null);

public sealed record RemoveExpiryCommand(Guid ExpiryId, Guid? ApprovalId = null);

public sealed record SetExpiryWarningCommand(int Days, Guid? ApprovalId = null);

/// <summary>Expiration dates on the counter (docs/SPRINT-51.md): what expires soon, dates of stock that is already there, and the check while selling.</summary>
public sealed class ExpiryHandler(IAuthorizationService authorization, ExpiryBook book, IStockExpiryRepository expiries, IStockRepository stock, IUnitRepository units,
    InventoryHandler inventory, BusinessAreas areas, IAppSettingsRepository settings, IUnitOfWork unitOfWork, IOutboxWriter outbox, IAuditLog auditLog, IIdGenerator ids, IClock clock)
{
    public const int DefaultWarnDays = 30;
    public const int MaxWarnDays = 365;

    /// <summary>A sale of an offline counter can still arrive, so a sold-out date is looked at a little longer.</summary>
    private const int ForgetAfterDays = 14;

    public static int WarnDays(string? saved) =>
        int.TryParse(saved, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is >= 1 and <= MaxWarnDays ? days : DefaultWarnDays;

    /// <param name="area">The service looked at; null = the whole branch.</param>
    public async Task<ExpiryList> SoonAsync(BusinessArea? area = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var days = WarnDays(await settings.GetAsync(AppSettingKeys.StockExpiryDays, cancellationToken));
        var today = await book.TodayAsync(actor.BranchId, cancellationToken);
        var until = today.AddDays(days);
        var products = await expiries.ProductsUntilAsync(actor.BranchId, until, cancellationToken);
        if (products.Count == 0)
        {
            return new ExpiryList([], days);
        }

        var work = await book.WorkAsync(actor.BranchId, products, cancellationToken);
        var sold = work.Values.SelectMany(w => w.Lots).Where(l => l.Left == 0 && l.Lot.ExpiresOn < today.AddDays(-ForgetAfterDays)).Select(l => l.Lot.Id).ToList();
        if (sold.Count > 0)
        {
            await unitOfWork.ExecuteLowAsync(ct => expiries.MarkUsedUpAsync(sold, ct), cancellationToken);
        }

        var items = (await stock.ListStockItemsAsync(actor.TenantId, products, cancellationToken)).ToDictionary(i => i.ProductId);
        var active = await areas.ActiveAsync(actor.TenantId, cancellationToken);
        var codes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        var rows = work.SelectMany(w => w.Value.Lots).Where(l => l.Left > 0 && l.Lot.ExpiresOn <= until && items.ContainsKey(l.Lot.ProductId))
            .Where(l => area is null || l.Lot.Area == ServiceRules.Place(area, items[l.Lot.ProductId].Areas, active))
            .Select(l => Row(l, items[l.Lot.ProductId], codes, today))
            .OrderBy(r => r.ExpiresOn).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new ExpiryList(rows, days);
    }

    public async Task<int> WarnDaysAsync(CancellationToken cancellationToken = default)
    {
        authorization.RequireSignedIn();
        return WarnDays(await settings.GetAsync(AppSettingKeys.StockExpiryDays, cancellationToken));
    }

    public async Task<ItemExpiries> OfItemAsync(Guid productId, BusinessArea? area = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var (item, place) = await ItemAsync(actor, productId, area, cancellationToken);
        var codes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        var today = await book.TodayAsync(actor.BranchId, cancellationToken);
        var (lots, undated) = await book.OfAsync(actor.BranchId, productId, place, cancellationToken);
        return new ItemExpiries(lots.Where(l => l.Left > 0).Select(l => Row(l, item, codes, today)).ToList(), undated, codes.GetValueOrDefault(item.BaseUnitId, "?"));
    }

    /// <summary>For everybody who sells. Null = nothing expired of it can be on the shelf, which is nearly always and is found out with one look-up.</summary>
    public async Task<ExpiredOnShelf?> CheckSaleAsync(Guid productId, BusinessArea? area = null, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var today = await book.TodayAsync(actor.BranchId, cancellationToken);
        if (!(await expiries.ListOpenAsync(actor.BranchId, [productId], cancellationToken)).Any(l => ExpiryEstimate.IsExpired(l.ExpiresOn, today)))
        {
            return null;
        }

        var (item, place) = await ItemAsync(actor, productId, area, cancellationToken);
        var (lots, _) = await book.OfAsync(actor.BranchId, productId, place, cancellationToken);
        var expired = lots.Where(l => l.Left > 0 && ExpiryEstimate.IsExpired(l.Lot.ExpiresOn, today)).ToList();
        if (expired.Count == 0)
        {
            return null;
        }

        var codes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        return new ExpiredOnShelf(item.Name, expired.Sum(l => l.Left), codes.GetValueOrDefault(item.BaseUnitId, "?"), expired[^1].Lot.ExpiresOn);
    }

    /// <summary>The expired (or almost expired) goods leave the shelf and the stock, as an adjustment with the reason Expired.</summary>
    /// <returns>The adjustment's number; null when none were left.</returns>
    public async Task<string?> TakeOutAsync(TakeOutExpiryCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryAdjust, command.ApprovalId, cancellationToken);
        if (command.Found < 0)
        {
            throw new ValidationException("Type how many you found, or 0 when none are left.");
        }

        string? number = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var (lot, item) = await LotAsync(actor, command.ExpiryId, ct);
            var now = clock.UtcNow;
            await book.CloseAsync(lot, now, ct);
            if (command.Found > 0)
            {
                var doc = Rule(() =>
                {
                    var found = new Quantity(command.Found);
                    var d = new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, StockDocumentType.Adjustment, now, actor.UserId);
                    d.SetHeader(null, null, AdjustmentReason.Expired, string.Create(CultureInfo.InvariantCulture, $"Expiration date {lot.ExpiresOn:MMM d, yyyy}"), now);
                    d.SetService(lot.Area, null, now);
                    d.ReplaceLines([new StockDocumentLine(lot.ProductId, item.BaseUnitId, found, found, Money.Zero, StockLineDirection.Out)], now);
                    return d;
                });
                await inventory.PostNewAsync(actor, doc, ct, datesHandled: true);
                number = doc.Number;
            }

            await AuditAsync(actor, "stock.expiry_taken_out", lot, new { lot.ExpiresOn, command.Found, number, approvedBy = actor.ApprovedBy }, ct);
        }, cancellationToken);
        return number;
    }

    /// <summary>Gives a date to goods that are in stock already; the stock stays as it is. The date may have passed: that is what gets looked for.</summary>
    public async Task AddAsync(AddExpiryCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryAdjust, command.ApprovalId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var (item, place) = await ItemAsync(actor, command.ProductId, command.Area, ct);
            var (_, undated) = await book.OfAsync(actor.BranchId, item.ProductId, place, ct);
            CheckAdded(command.Quantity, undated);
            await book.AddAsync(actor.TenantId, actor.BranchId, item.ProductId, place, command.ExpiresOn, new Quantity(command.Quantity), null, null, clock.UtcNow, ct);
            await auditLog.AppendAsync(new AuditEntry("stock.expiry_added", "product", item.ProductId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null,
                AuditJson.Of(new { command.ExpiresOn, command.Quantity, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>The same words on the counter and the portal.</summary>
    internal static void CheckAdded(decimal quantity, decimal undated)
    {
        if (quantity <= 0)
        {
            throw new ValidationException("Type how many have this date.");
        }

        if (quantity > undated)
        {
            throw new ValidationException(undated == 0 ? "All of the stock has a date already. Remove a wrong date first."
                : string.Create(CultureInfo.CurrentCulture, $"Only {undated:0.###} in stock have no date yet."));
        }
    }

    /// <summary>A wrong date: the goods stay in stock, without a date.</summary>
    public async Task RemoveAsync(RemoveExpiryCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryAdjust, command.ApprovalId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var (lot, _) = await LotAsync(actor, command.ExpiryId, ct);
            await book.CloseAsync(lot, clock.UtcNow, ct);
            await AuditAsync(actor, "stock.expiry_removed", lot, new { lot.ExpiresOn, approvedBy = actor.ApprovedBy }, ct);
        }, cancellationToken);
    }

    public async Task SetWarnDaysAsync(SetExpiryWarningCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryAdjust, command.ApprovalId, cancellationToken);
        CheckWarnDays(command.Days);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var before = WarnDays(await settings.GetAsync(AppSettingKeys.StockExpiryDays, ct));
            await settings.SetAsync(AppSettingKeys.StockExpiryDays, command.Days.ToString(CultureInfo.InvariantCulture), ct);
            await outbox.EnqueueAsync(InventoryEvents.ExpiryWarningSet, "branch", actor.BranchId, new { actor.TenantId, actor.BranchId, command.Days }, ct);
            await auditLog.AppendAsync(new AuditEntry("stock.expiry_warning_set", "branch", actor.BranchId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
                AuditJson.Of(new { days = before }), AuditJson.Of(new { command.Days, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    internal static void CheckWarnDays(int days)
    {
        if (days is < 1 or > MaxWarnDays)
        {
            throw new ValidationException($"Type a number of days from 1 to {MaxWarnDays}.");
        }
    }

    private async Task<(StockItem Item, BusinessArea Place)> ItemAsync(Actor actor, Guid productId, BusinessArea? area, CancellationToken ct)
    {
        var item = (await stock.ListStockItemsAsync(actor.TenantId, [productId], ct)).SingleOrDefault() ?? throw new ValidationException("This is not an active stock item.");
        return (item, ServiceRules.Place(area, item.Areas, await areas.ActiveAsync(actor.TenantId, ct)));
    }

    private async Task<(StockExpiry Lot, StockItem Item)> LotAsync(Actor actor, Guid id, CancellationToken ct)
    {
        var lot = await expiries.GetAsync(id, ct);
        if (lot is null || lot.TenantId != actor.TenantId || lot.BranchId != actor.BranchId)
        {
            throw new ValidationException("This expiration date was not found.");
        }

        if (!lot.IsOpen)
        {
            throw new ValidationException("This date was already taken out or removed, maybe on another counter.");
        }

        var item = (await stock.ListStockItemsAsync(actor.TenantId, [lot.ProductId], ct)).SingleOrDefault() ?? throw new ValidationException("This is not an active stock item.");
        return (lot, item);
    }

    private Task AuditAsync(Actor actor, string action, StockExpiry lot, object values, CancellationToken ct) =>
        auditLog.AppendAsync(new AuditEntry(action, "product", lot.ProductId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(values)), ct);

    private static ExpiryRow Row(ExpiryOnShelf l, StockItem item, Dictionary<Guid, string> codes, DateOnly today) =>
        new(l.Lot.Id, item.ProductId, item.Sku, item.Name, codes.GetValueOrDefault(item.BaseUnitId, "?"), l.Lot.Area, l.Lot.ExpiresOn, l.Left, l.Lot.ExpiresOn.DayNumber - today.DayNumber);

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
