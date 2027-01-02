using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Portal;

public sealed record PortalExpiryRow(PortalExpiry Item, int DaysLeft)
{
    public bool IsExpired => DaysLeft < 0;
}

public sealed record PortalExpiryView(IReadOnlyList<PortalStore> Stores, PortalStore? Store, IReadOnlyList<PortalExpiryRow> Rows, int Days);

/// <param name="Days">The branch's warning, in days before the date.</param>
public sealed record PortalItemExpiryView(IReadOnlyList<PortalExpiryRow> Rows, decimal Undated, int Days);

/// <summary>Expiration dates on the portal (docs/SPRINT-51.md): the rules of the counters' <see cref="ExpiryHandler"/>.</summary>
public sealed class PortalExpiryHandler(IPortalExpiryStore expiries, PortalStockHandler stock, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts,
    PortalItemFilters filters)
{
    public async Task<PortalExpiryView> SoonAsync(PortalActor actor, Guid? storeId, BusinessArea? service, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        if ((stores.FirstOrDefault(s => s.Id == storeId) ?? stores.FirstOrDefault()) is not { } store)
        {
            return new PortalExpiryView(stores, null, [], ExpiryHandler.DefaultWarnDays);
        }

        var zone = PortalPeriod.Zone(store.TimeZone);
        var today = ExpiryEstimate.Today(clock.UtcNow, zone);
        var days = await expiries.DaysAsync(actor.TenantId, store.Id, ct);
        var places = await filters.PlacesAsync(actor, ct);
        var rows = (await expiries.SoonAsync(actor.TenantId, store.Id, today.AddDays(days), clock.UtcNow, zone, ct))
            .Where(r => service is null || r.Service == places.Of(r.ProductId, service));
        return new PortalExpiryView(stores, store, Rows(rows, today), days);
    }

    public async Task<PortalItemExpiryView> OfItemAsync(PortalActor actor, PortalStore store, Guid productId, BusinessArea service, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(store);
        var zone = PortalPeriod.Zone(store.TimeZone);
        var found = await expiries.OfItemAsync(actor.TenantId, store.Id, productId, service, clock.UtcNow, zone, ct);
        return new PortalItemExpiryView(Rows(found.Rows, ExpiryEstimate.Today(clock.UtcNow, zone)), found.Undated, await expiries.DaysAsync(actor.TenantId, store.Id, ct));
    }

    /// <summary>One open date with what is left of it; null when it was taken out or removed.</summary>
    public async Task<(PortalStore Store, PortalExpiryRow Row)?> FindAsync(PortalActor actor, Guid storeId, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var store = await StoreAsync(actor, storeId, ct);
        return await expiries.OpenAsync(actor.TenantId, store.Id, id, ct) is { } open
            && (await OfItemAsync(actor, store, open.ProductId, open.Service, ct)).Rows.FirstOrDefault(r => r.Item.Id == id) is { } row ? (store, row) : null;
    }

    private static List<PortalExpiryRow> Rows(IEnumerable<PortalExpiry> rows, DateOnly today) =>
        rows.Select(r => new PortalExpiryRow(r, r.ExpiresOn.DayNumber - today.DayNumber)).ToList();

    /// <summary>The goods leave the stock as an adjustment with the reason Expired; with nothing found only the date is closed.</summary>
    /// <param name="formId">Made with the form: sending the same form twice takes them out once.</param>
    /// <returns>The document's number; null when none were left.</returns>
    public async Task<string?> TakeOutAsync(PortalActor actor, Guid formId, Guid storeId, Guid id, decimal found, CancellationToken ct = default)
    {
        var (store, row) = await OpenAsync(actor, storeId, id, ct);
        if (row is null)
        {
            throw new PortalCatalogException("This date was already taken out or removed.");
        }

        if (found < 0)
        {
            throw new PortalCatalogException("Type how many you found, or 0 when none are left.");
        }

        if (found == 0)
        {
            await expiries.CloseAsync(actor.TenantId, store.Id, id, clock.UtcNow, ct);
            await audit.WriteAsync(actor.TenantId, actor.UserId, "stock.expiry_none_left", Words(store, row), ct);
            return null;
        }

        return await stock.TakeExpiredAsync(actor, store, formId, row, found, ct);
    }

    public async Task AddAsync(PortalActor actor, Guid storeId, Guid productId, BusinessArea? service, decimal? quantity, DateOnly? expiresOn, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, storeId, ct);
        if (expiresOn is not { } date || !StockExpiry.IsPossible(date))
        {
            throw new PortalCatalogException("Choose the expiration date on the pack.");
        }

        var product = await stock.ProductAsync(actor, productId, ct);
        var amount = decimal.Round(quantity ?? 0, 4);
        Check(() => ExpiryHandler.CheckAdded(amount, decimal.MaxValue));
        var place = (await filters.PlacesAsync(actor, ct)).Of(productId, service);
        var undated = await expiries.AddAsync(actor.TenantId, store.Id, productId, place, date, amount, clock.UtcNow, PortalPeriod.Zone(store.TimeZone), ct);
        Check(() => ExpiryHandler.CheckAdded(amount, undated));
        await audit.WriteAsync(actor.TenantId, actor.UserId, "stock.expiry_added", string.Create(CultureInfo.InvariantCulture,
            $"{store.Code}: {product.Sku} {product.Name}: {amount:0.####} expire on {date:MMM d, yyyy}"), ct);
    }

    /// <summary>A wrong date; the goods stay in stock without one.</summary>
    public async Task RemoveAsync(PortalActor actor, Guid storeId, Guid id, CancellationToken ct = default)
    {
        var (store, row) = await OpenAsync(actor, storeId, id, ct);
        if (row is null)
        {
            return; // gone already
        }

        await expiries.CloseAsync(actor.TenantId, store.Id, id, clock.UtcNow, ct);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "stock.expiry_removed", Words(store, row), ct);
    }

    public async Task SetDaysAsync(PortalActor actor, Guid storeId, int? days, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, storeId, ct);
        Check(() => ExpiryHandler.CheckWarnDays(days ?? 0));
        await expiries.SetDaysAsync(actor.TenantId, store.Id, days!.Value, clock.UtcNow, ct);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "stock.expiry_warning_set", $"{store.Code}: {days} days before", ct);
    }

    private static string Words(PortalStore store, PortalExpiry row) =>
        string.Create(CultureInfo.InvariantCulture, $"{store.Code}: {row.Sku} {row.Name}: {row.ExpiresOn:MMM d, yyyy}");

    private async Task<(PortalStore Store, PortalExpiry? Row)> OpenAsync(PortalActor actor, Guid storeId, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, storeId, ct);
        return (store, await expiries.OpenAsync(actor.TenantId, store.Id, id, ct));
    }

    private async Task<PortalStore> StoreAsync(PortalActor actor, Guid storeId, CancellationToken ct) =>
        (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == storeId) ?? throw new PortalNotFoundException("That branch is not in your business.");

    private static void Check(Action rule)
    {
        try
        {
            rule();
        }
        catch (ValidationException ex)
        {
            throw new PortalCatalogException(ex.Message);
        }
    }
}
