using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Portal;

/// <summary>What is changed together, in one pop-up.</summary>
public enum CounterPart
{
    Printer,
    SignIn,
    Cash,
    Selling,
    Food,
    FastFood,
    Gadgets,
}

/// <summary>One counter with its settings.</summary>
/// <param name="Settings">Null: its app has not sent them yet (older app, or not synced since the update).</param>
/// <param name="PortalAt">When they were last saved here; null = as the counter sent them.</param>
/// <param name="Services">What its branch sells.</param>
/// <param name="CounterVersion">The counter's last upload that is in them.</param>
/// <param name="IsWaiting">Saved here while the counter is offline: it has not been in contact since.</param>
public sealed record PortalCounter(PortalDevice Device, CounterSettings? Settings, long RowVersion, DateTimeOffset? PortalAt, BusinessArea Services, long CounterVersion, bool IsWaiting)
{
    /// <summary>Its app is too old to send its settings.</summary>
    public bool NeedsUpdate => !(Version.TryParse(Device.AppVersion, out var app) && app >= PortalCounterSettingsHandler.FirstApp);

    /// <summary>What there is to set on this counter: the parts of a service only where the branch has it.</summary>
    public IEnumerable<CounterPart> Parts => Enum.GetValues<CounterPart>().Where(Has);

    public bool Has(CounterPart part) => Settings is { } s && part switch
    {
        CounterPart.Printer => s.Printer is not null,
        CounterPart.SignIn => s.SignIn is not null,
        CounterPart.Cash => s.Cash is not null,
        CounterPart.Selling => s.Selling is not null,
        CounterPart.Food => s.Food is not null && Services.HasFlag(BusinessArea.Carinderia),
        CounterPart.FastFood => s.FastFood is not null && Services.HasFlag(BusinessArea.FastFood),
        _ => s.Gadgets is not null && Services.HasFlag(BusinessArea.Gadgets),
    };
}

/// <summary>
/// The settings of each counter, on the owner's portal (docs/SPRINT-40.md). A counter sends its own; what is saved here reaches it within moments, or when it is
/// online again. Nothing changes on any counter before the owner saves something here.
/// </summary>
public sealed class PortalCounterSettingsHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    /// <summary>The first app that sends its settings.</summary>
    public static readonly Version FirstApp = new(0, 43, 0);

    /// <summary>The counters in use, by branch and name.</summary>
    public async Task<IReadOnlyList<PortalCounter>> ListAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = clock.UtcNow;
        var services = await PortalBusinesses.ActiveAsync(accounts, actor.TenantId, await queries.StoresAsync(actor.TenantId, cancellationToken), now, cancellationToken);
        var records = (await store.MasterAsync(actor.TenantId, CounterSettingsSync.Kind, cancellationToken)).ToDictionary(r => r.Id);
        return (await queries.DevicesAsync(actor.TenantId, cancellationToken)).Where(d => !d.IsBlocked)
            .OrderBy(d => d.StoreName, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(d =>
            {
                var record = records.GetValueOrDefault(d.Id);
                var sent = record is null ? null : Read(record.PayloadJson);
                return new PortalCounter(d, sent?.Settings, sent is null ? 0 : record!.RowVersion, sent?.PortalAt, services.GetValueOrDefault(d.StoreId), sent?.CounterVersion ?? 0,
                    sent?.PortalAt is { } at && !(d.LastSyncAt >= at) && !(now - d.LastSyncAt <= StockFreshnessHandler.TillSilent));
            }).ToList();
    }

    /// <param name="version">The version the page showed.</param>
    /// <param name="change">Only the part that was changed; the others are null.</param>
    /// <param name="also">Other counters that get the same part.</param>
    public async Task SaveAsync(PortalActor actor, Guid counterId, long version, CounterSettings change, IReadOnlyCollection<Guid> also,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(also);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var part = PartOf(change);
        var counters = await ListAsync(actor, cancellationToken);
        var counter = Find(counters, counterId);
        if (counter.RowVersion != version)
        {
            throw new PortalCatalogException($"The settings were changed on {counter.Device.Name} while you were editing. Open this again and redo your change.");
        }

        if (change.Printer is { } printer && (also.Count > 0
            || (printer.IsChosenOnCounter && (counter.Settings?.Printer is not { } own || own.Connection != printer.Connection || own.Name != printer.Name))))
        {
            throw new PortalCatalogException("A Bluetooth or USB printer is chosen on the counter itself.");
        }

        PortalNewProductHandler.Rule(() =>
        {
            change.Validate();
            return true;
        });
        var now = clock.UtcNow;
        var writes = new List<PortalMasterWrite>();
        var done = new List<string>();
        foreach (var c in also.Where(id => id != counterId).Distinct().Select(id => Find(counters, id)).Prepend(counter))
        {
            if (!c.Has(part))
            {
                throw new PortalCatalogException($"{c.Device.Name} does not have this setting. Leave it out.");
            }

            var after = c.Settings!.Take(change, null);
            if (after == c.Settings)
            {
                continue;
            }

            var payload = JsonSerializer.Serialize(new CounterSettingsPayload(c.Device.Id, actor.TenantId, after, c.RowVersion + 1, c.CounterVersion, now), CounterSettingsSync.Json);
            writes.Add(new PortalMasterWrite(CounterSettingsSync.Kind, c.Device.Id, null, c.RowVersion, c.RowVersion + 1, payload));
            var before = CounterSettingWords.Rows(c.Settings, part).ToDictionary(r => r.Key, r => r.Value);
            done.Add($"{c.Device.Name} ({c.Device.StoreName}): "
                + string.Join("; ", CounterSettingWords.Rows(after, part).Where(r => before.GetValueOrDefault(r.Key) != r.Value).Select(r => $"{r.Label}: {r.Value}")));
        }

        if (writes.Count == 0)
        {
            return;
        }

        if (!await store.SaveAsync(actor.TenantId, actor.UserId, writes, now, cancellationToken))
        {
            throw new PortalCatalogException("The settings were changed on a counter while you were editing. Open this again and redo your change.");
        }

        foreach (var line in done)
        {
            await audit.WriteAsync(actor.TenantId, actor.UserId, "counter_settings.saved", line, cancellationToken);
        }
    }

    private static PortalCounter Find(IReadOnlyList<PortalCounter> counters, Guid id) =>
        counters.FirstOrDefault(c => c.Device.Id == id) ?? throw new PortalCatalogException("That counter is not in use in your business.");

    private static CounterPart PartOf(CounterSettings change)
    {
        object?[] parts = [change.Printer, change.SignIn, change.Cash, change.Selling, change.Food, change.FastFood, change.Gadgets];
        return parts.Count(p => p is not null) == 1 ? (CounterPart)Array.FindIndex(parts, p => p is not null)
            : throw new ArgumentException("One part at a time.", nameof(change));
    }

    private static CounterSettingsPayload? Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return CounterSettingsSync.Read(doc.RootElement);
    }
}

/// <param name="Key">The box of it in the form.</param>
public sealed record CounterSettingRow(string Key, string Label, string Value);

/// <summary>The settings of a counter in plain words, for the portal's lists and its audit log. The names are the ones in the app.</summary>
public static class CounterSettingWords
{
    public static string Title(CounterPart part) => part switch
    {
        CounterPart.Printer => "Receipt printer",
        CounterPart.SignIn => "Sign-in and lock",
        CounterPart.Cash => "Shift and cash drawer",
        CounterPart.Selling => "Discount and receipt",
        CounterPart.Food => "Carinderia",
        CounterPart.FastFood => "Fast food & café",
        _ => "Computers & gadgets",
    };

    /// <summary>The service a part belongs to; null = for everything the counter sells.</summary>
    public static BusinessArea? ServiceOf(CounterPart part) => part switch
    {
        CounterPart.Food => BusinessArea.Carinderia,
        CounterPart.FastFood => BusinessArea.FastFood,
        CounterPart.Gadgets => BusinessArea.Gadgets,
        _ => null,
    };

    public static CounterPart? PartOf(BusinessArea service) => service switch
    {
        BusinessArea.Carinderia => CounterPart.Food,
        BusinessArea.FastFood => CounterPart.FastFood,
        BusinessArea.Gadgets => CounterPart.Gadgets,
        _ => null,
    };

    public static IReadOnlyList<CounterSettingRow> Rows(CounterSettings settings, CounterPart part)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return part switch
        {
            CounterPart.Printer when settings.Printer is { } p =>
            [
                new("connection", "Printer", Printer(p)),
                new("paper", "Paper width", $"{p.Paper} mm"),
                new("drawer", "Open the drawer on a cash sale", YesNo(p.OpenDrawer)),
            ],
            CounterPart.SignIn when settings.SignIn is { } s =>
            [
                new("style", "Sign-in screen", s.Style == SignInStyle.Username ? "Type the username" : "Buttons with names"),
                new("pause", "Sign in by itself", Pause(s.AutoSignInMilliseconds)),
                new("lock", "Lock when not used", "After " + Many(s.AutoLockMinutes, "minute")),
                new("wrong", "Wrong PIN", $"Locked after {Many(s.MaxFailedAttempts, "try", "tries")}"),
                new("pin", "Shortest new PIN", Many(s.MinPinLength, "digit")),
                new("approval", "A manager's approval lasts", Many(s.ApprovalValidSeconds, "second")),
            ],
            CounterPart.Cash when settings.Cash is { } c =>
            [
                new("shift", "Open a shift before selling", c.ShiftRequired ? "Needed" : "Not needed"),
                new("shared", "Cash drawer", c.SharedDrawer ? "Shared by all cashiers" : "Only the cashier who opened the shift"),
                new("blind", "Count at closing", c.BlindCount ? "Expected cash is hidden" : "Expected cash is shown"),
                new("fund", "Usual starting cash", Peso(c.StartingFund)),
                new("variance", "Short or over needs a manager", c.VarianceThreshold == 0 ? "Always" : "Above " + Peso(c.VarianceThreshold)),
            ],
            CounterPart.Selling when settings.Selling is { } s =>
            [
                new("discount", "Largest discount without a manager", s.DiscountLimitPercent.ToString("0.##", CultureInfo.InvariantCulture) + "%"),
                new("footer", "Last line of the receipt", string.IsNullOrWhiteSpace(s.ReceiptFooter) ? "None" : s.ReceiptFooter),
            ],
            CounterPart.Food when settings.Food is { } f =>
            [
                new("order", "New orders start as", f.DefaultOrderType == OrderType.TakeOut ? "Take-out" : "Dine-in"),
                new("tickets", "Kitchen tickets", OnOff(f.KitchenTickets)),
                new("tips", "Tips at payment", OnOff(f.Tips)),
            ],
            CounterPart.FastFood when settings.FastFood is { } f =>
            [
                new("late", "An order is late after", Many(f.LateMinutes, "minute")),
                new("print", "Print the kitchen ticket by itself", YesNo(f.PrintKitchenTickets)),
            ],
            CounterPart.Gadgets when settings.Gadgets is { } g =>
            [
                new("quote", "A quotation is good for", Many(g.QuotationDays, "day")),
                new("reserve", "A reservation is kept for", Many(g.ReservationDays, "day")),
                new("seller", "Ask who sold it before payment", YesNo(g.AskSalesperson)),
                new("deposit", "Rule about deposits", g.DepositRule),
            ],
            _ => [],
        };
    }

    public static string Printer(CounterPrinter printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return printer.Connection switch
        {
            CounterPrinterConnection.Network => $"Network, {printer.Host}{(printer.Port == 9100 ? string.Empty : $":{printer.Port}")}",
            CounterPrinterConnection.Bluetooth => $"Bluetooth, {printer.Name ?? "chosen on the counter"}",
            CounterPrinterConnection.ThisPc => $"USB, {printer.Name ?? "chosen on the counter"}",
            _ => "None, shows on the screen",
        };
    }

    public static string Pause(int milliseconds) => milliseconds == 0 ? "Off" : $"After {(milliseconds / 1000m).ToString("0.#", CultureInfo.InvariantCulture)} {(milliseconds == 1000 ? "second" : "seconds")}";

    private static string Many(int count, string one, string? many = null) => $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? one : many ?? one + "s")}";

    private static string Peso(decimal amount) => "₱" + amount.ToString("#,0.##", CultureInfo.InvariantCulture);

    private static string YesNo(bool on) => on ? "Yes" : "No";

    private static string OnOff(bool on) => on ? "On" : "Off";
}
