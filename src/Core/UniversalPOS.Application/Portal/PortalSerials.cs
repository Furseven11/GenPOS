using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Portal;

public sealed record PortalSerialStep(DateTimeOffset At, string What, string? Number, string? Party, string? Note, string? Who);

/// <param name="Text">As forms send it: two IMEIs in one text.</param>
/// <param name="Problem">"Sold twice", "Sold without being scanned in", or null.</param>
/// <param name="Since">When it last came into the branch.</param>
public sealed record PortalSerialUnit(Guid StoreId, string StoreName, Guid ProductId, string Sku, string ProductName, string Serial, string Text, string Display,
    SerialState State, string? Supplier, DateTimeOffset? Since, string? SaleNumber, DateTimeOffset? SoldAt, string? Customer, string? Warranty, string? Problem,
    DateTimeOffset ChangedAt, IReadOnlyList<PortalSerialStep> Steps)
{
    public bool NeedsCheck => Problem == PortalSerials.NeverScanned;

    public bool InStock => State is SerialState.InStock or SerialState.SetAside;
}

public enum PortalSerialShow
{
    /// <summary>Everything that is at the branch: in stock, set aside, in for repair, bad units.</summary>
    Here = 1,
    All = 2,
    ToCheck = 3,
}

public sealed record PortalSerialList(IReadOnlyList<PortalStore> Stores, PortalStore? Store, PortalSerialShow Show, string? Search, IReadOnlyList<PortalSerialUnit> Units,
    bool More, string? TimeZone);

public sealed record PortalSerialView(PortalStore Store, PortalSerialUnit Unit, bool CanChange);

/// <summary>Reads serial numbers as typed on the portal's forms, and works units out with the counters' own rules.</summary>
public static class PortalSerials
{
    public const int MaxAtOnce = 1000;

    public const string NeverScanned = "Sold without being scanned in";

    /// <summary>One unit per row. Two IMEIs of one phone stand on one row with a slash, a comma or a space between them.</summary>
    /// <exception cref="PortalCatalogException">A serial is not valid for this item.</exception>
    public static IReadOnlyList<UnitSerial> Read(string? typed, SerialTracking kind, string productName)
    {
        var rows = (typed ?? string.Empty).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var units = kind == SerialTracking.DualImei
            ? rows.Select(r => string.Join(UnitSerial.Pair, r.Split(['/', ',', ';', ' ', '\t', UnitSerial.Pair], StringSplitOptions.RemoveEmptyEntries)))
            : rows.SelectMany(r => r.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return PortalNewProductHandler.Rule(() => UnitSerial.ParseAll(units, kind, productName));
    }

    /// <summary>One save is one transaction that every counter of the branch waits for.</summary>
    internal static void CheckTotal(int serials)
    {
        if (serials > MaxAtOnce)
        {
            throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture, $"At most {MaxAtOnce:#,0} serial numbers at a time. Do it in two parts."));
        }
    }

    /// <summary>At most one serial for each unit; the rest can be added later, as on a counter.</summary>
    internal static void CheckCount(string productName, int serials, decimal quantityInBase)
    {
        if (serials > 0 && quantityInBase != decimal.Truncate(quantityInBase))
        {
            throw new PortalCatalogException($"{productName} has serial numbers, so it is counted in whole units.");
        }

        if (serials > quantityInBase)
        {
            throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                $"{productName}: the quantity is {quantityInBase:0.####} but there are {serials} serial numbers."));
        }
    }

    internal static List<PortalSerialUnit> Units(IEnumerable<CloudSerialEntry> entries, DateOnly today) =>
        GadgetSyncHandler.Units(entries).Select(x => new PortalSerialUnit(x.BranchId, x.StoreName, x.Unit.ProductId, x.Unit.Sku, x.Unit.ProductName, x.Unit.Serial,
            x.Unit.UnitSerial.Text, x.Unit.UnitSerial.Display, x.Unit.State, x.Unit.SupplierName, x.Unit.ReceivedAt, x.Unit.SaleNumber, x.Unit.SoldAt, x.Unit.CustomerName,
            x.Unit.Warranty?.StateOn(today), x.Unit.SoldTwice ? "Sold twice" : x.Unit.NeedsCheck ? NeverScanned : null, x.Unit.UpdatedAt,
            x.Unit.Entries.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
                .Select(e => new PortalSerialStep(e.OccurredAt, SerialUnit.EntryName(e.Type), e.DocumentNumber, e.Party, e.Note, e.UserName)).ToList())).ToList();

    /// <summary>
    /// The records of a step, or why it can't be done. <paramref name="known"/> holds every step of the units it names, in all branches. The branch stands
    /// where a counter and its user would, as in every record made on the portal.
    /// </summary>
    public static IReadOnlyList<SerialEntryPayload> Decide(PortalSerialWrite write, IReadOnlyList<CloudSerialEntry> known, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(write);
        var units = GadgetSyncHandler.Units(known).ToList();
        var seen = new HashSet<Guid>();
        var result = new List<SerialEntryPayload>();
        foreach (var c in write.Changes)
        {
            // Either IMEI of a dual-SIM phone means the same unit.
            bool Same(SerialUnit u) => u.ProductId == c.ProductId && Codes(u.UnitSerial).Intersect(Codes(c.Serial)).Any();
            var here = units.Where(x => x.BranchId == write.StoreId && Same(x.Unit)).Select(x => x.Unit).FirstOrDefault();
            var serial = here is null ? c.Serial : new UnitSerial(here.Serial, here.Serial2 ?? (c.Serial.First == here.Serial ? c.Serial.Second : null));
            if (!seen.Add(SerialUnit.IdFor(write.StoreId, c.ProductId, serial.First)))
            {
                throw new PortalCatalogException($"{c.ProductName}: {serial.Display} is on it twice.");
            }

            if (c.Needs == PortalSerialNeeds.Away && here is { State: not (SerialState.Moved or SerialState.Removed) })
            {
                continue;
            }

            if (c.Needs is PortalSerialNeeds.NotInStock or PortalSerialNeeds.NotInStockHere && here is { CanBeSold: true })
            {
                throw new PortalCatalogException($"{c.ProductName}: {serial.Display} is already in stock.");
            }

            if (c.Needs == PortalSerialNeeds.NotInStock && units.FirstOrDefault(x => x.BranchId != write.StoreId && x.Unit.CanBeSold && Same(x.Unit)) is { Unit: not null } other)
            {
                throw new PortalCatalogException($"{c.ProductName}: {serial.Display} is in stock at {other.StoreName}. Send it here with a transfer.");
            }

            if (c.Needs == PortalSerialNeeds.InStockHere)
            {
                EnsureInStock(c.ProductName, serial, here);
            }

            var entry = PortalNewProductHandler.Rule(() => new SerialEntry(Guid.CreateVersion7(), c.Type, write.StoreId, write.StoreId, PortalTransferHandler.By,
                GadgetTime.After(at, here?.Entries.Select(e => e.OccurredAt) ?? []), write.DocumentId, write.DocumentNumber, c.Party, c.Note));
            result.Add(new SerialEntryPayload(entry.Id, c.ProductId, c.Sku, c.ProductName, serial.First, serial.Second, entry.Type, entry.UserId, entry.UserName,
                entry.OccurredAt, entry.DocumentId, entry.DocumentNumber, entry.Party, entry.Note, null, null, null));
        }

        return result;
    }

    internal static IEnumerable<string> Codes(UnitSerial s) => s.Second is null ? [s.First] : [s.First, s.Second];

    private static void EnsureInStock(string product, UnitSerial serial, SerialUnit? unit)
    {
        if (unit is null)
        {
            throw new PortalCatalogException($"{product}: {serial.Display} is not on this branch's list of units. Check it, or add it first on the item's stock page.");
        }

        if (unit.State == SerialState.SetAside)
        {
            var holder = unit.Entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).Last(e => e.Type == SerialEntryType.SetAside);
            throw new PortalCatalogException($"{product}: {serial.Display} is set aside for {holder.Party ?? "a customer"} ({holder.DocumentNumber}).");
        }

        if (unit.State != SerialState.InStock)
        {
            throw new PortalCatalogException($"{product}: {serial.Display} is {SerialLedger.Where(unit)}.");
        }
    }
}

/// <summary>
/// The Serial numbers page of the portal (docs/SPRINT-38.md): find a unit, add the ones that were never scanned in, take a wrong one off the list, and mark
/// units as checked. The rules are the counters' own (SerialHandler). It never changes the stock.
/// </summary>
public sealed class PortalSerialHandler(IPortalSerialStore serials, IPortalCatalogStore catalog, IPortalReportQueries reports, IPortalQueries queries,
    IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    public const int Shown = 200;

    public async Task<PortalSerialList> ListAsync(PortalActor actor, Guid? storeId, PortalSerialShow show, string? search, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        var store = stores.FirstOrDefault(s => s.Id == storeId);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var entries = show switch
        {
            PortalSerialShow.All => await serials.LatestAsync(actor.TenantId, store?.Id, null, text, Shown + 1, ct),
            PortalSerialShow.ToCheck => await reports.SuspectSerialsAsync(actor.TenantId, Shown + 1, ct),
            _ => await serials.HereAsync(actor.TenantId, store?.Id, null, text, Shown + 1, ct),
        };
        var units = PortalSerials.Units(entries, Today(store ?? stores.FirstOrDefault()));
        var more = units.Count > Shown;
        units = units.Where(u => show switch
        {
            PortalSerialShow.All => true,
            PortalSerialShow.ToCheck => u.Problem is not null && (store is null || u.StoreId == store.Id) && (text is null || Matches(u, text)),
            _ => u.State is not (SerialState.Sold or SerialState.Moved or SerialState.Removed),
        }).OrderByDescending(u => u.ChangedAt).Take(Shown).ToList();
        return new PortalSerialList(stores, store, show, text, units, more, (store ?? stores.FirstOrDefault())?.TimeZone);
    }

    private static bool Matches(PortalSerialUnit u, string text) =>
        new[] { u.Text, u.ProductName, u.Sku }.Any(t => t.Contains(text, StringComparison.OrdinalIgnoreCase));

    public async Task<PortalSerialView> GetAsync(PortalActor actor, Guid storeId, Guid productId, string? serial, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var store = (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == storeId) ?? throw NotHere();
        var code = PortalGadgets.Code(serial) ?? throw NotHere();
        var unit = PortalSerials.Units(await serials.UnitAsync(actor.TenantId, storeId, productId, code, ct), Today(store)).FirstOrDefault() ?? throw NotHere();
        return new PortalSerialView(store, unit, PortalPlan.HasCentral(await accounts.ForTenantAsync(actor.TenantId, ct)));
    }

    /// <summary>Units that are in stock already but were never scanned in. The stock stays as it is.</summary>
    /// <returns>How many were added.</returns>
    public async Task<int> RegisterAsync(PortalActor actor, Guid storeId, Guid productId, string? typed, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == storeId) ?? throw new PortalNotFoundException("That branch is not in your business.");
        var found = await catalog.ProductAsync(actor.TenantId, productId, ct) ?? throw new PortalNotFoundException("This product is not in your business.");
        using var doc = System.Text.Json.JsonDocument.Parse(found.PayloadJson);
        var product = ProductPayload.Read(doc.RootElement) ?? throw new PortalCatalogException("This product's record is incomplete. Save it once on a counter.");
        if (product.Gadget is not { Serials: not SerialTracking.None and var kind })
        {
            throw new PortalCatalogException($"{product.Name} is not set up with serial numbers. Turn them on in the product.");
        }

        var units = PortalSerials.Read(typed, kind, product.Name);
        if (units.Count == 0)
        {
            throw new PortalCatalogException("Scan or type the serial numbers.");
        }

        PortalSerials.CheckTotal(units.Count);

        await serials.SaveAsync(actor.TenantId, new PortalSerialWrite(store.Id, units.Select(u => new PortalSerialChange(productId, product.Sku, product.Name, u,
            SerialEntryType.Registered, PortalSerialNeeds.NotInStock)).ToList()), clock.UtcNow, ct);
        await AuditAsync(actor, "serials.registered", $"{store.Code}: {product.Sku} {product.Name}: {string.Join(", ", units.Select(u => u.Display))}", ct);
        return units.Count;
    }

    /// <summary>Takes a serial that was typed wrong, or is no longer here, off the list. The stock stays as it is.</summary>
    public async Task TakeOffAsync(PortalActor actor, Guid storeId, Guid productId, string serial, string? reason, CancellationToken ct = default)
    {
        var note = string.IsNullOrWhiteSpace(reason) ? throw new PortalCatalogException("Type the reason.") : reason.Trim();
        await WriteAsync(actor, storeId, productId, serial, SerialEntryType.Removed, PortalSerialNeeds.InStockHere, note, "serials.taken_out", ct);
    }

    /// <summary>The owner looked at a unit that was sold without ever being scanned in.</summary>
    public Task CheckAsync(PortalActor actor, Guid storeId, Guid productId, string serial, string? note, CancellationToken ct = default) =>
        WriteAsync(actor, storeId, productId, serial, SerialEntryType.Checked, PortalSerialNeeds.Nothing, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), "serials.checked", ct);

    private async Task WriteAsync(PortalActor actor, Guid storeId, Guid productId, string serial, SerialEntryType type, PortalSerialNeeds needs, string? note, string action,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var (store, unit, _) = await GetAsync(actor, storeId, productId, serial, ct);
        await serials.SaveAsync(actor.TenantId, new PortalSerialWrite(storeId, [new PortalSerialChange(productId, unit.Sku, unit.ProductName, GadgetSales.Split(unit.Text), type,
            needs, Note: note)]), clock.UtcNow, ct);
        await AuditAsync(actor, action, $"{store.Code}: {unit.Sku} {unit.ProductName}: {unit.Display}{(note is null ? string.Empty : ", " + note)}", ct);
    }

    private Task AuditAsync(PortalActor actor, string action, string text, CancellationToken ct) =>
        audit.WriteAsync(actor.TenantId, actor.UserId, action, text.Length <= 900 ? text : text[..900], ct);

    private DateOnly Today(PortalStore? store) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, PortalPeriod.Zone(store?.TimeZone)).DateTime);

    private static PortalNotFoundException NotHere() => new("This serial number is not at that branch.");
}
