using System.Security.Cryptography;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>
/// The cashier's side of self-ordering (docs/SPRINT-19.md §4): the "Waiting to pay" list, opening an order into the cart, and the
/// set-up. The checkout closes an order when it is paid.
/// </summary>
public sealed class SelfOrderDesk(
    IAuthorizationService authorization,
    Licensing.LicenceGate licences,
    ISelfOrderRepository orders,
    IAppSettingsRepository appSettings,
    ITenantRepository tenants,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock,
    KioskPairing pairing,
    SelfOrderSignal signal)
{
    /// <summary>A pause ends by itself after this long, so nobody forgets it.</summary>
    public static readonly TimeSpan PauseTime = TimeSpan.FromMinutes(30);

    /// <summary>Orders waiting for payment, the longest waiting first.</summary>
    public async Task<IReadOnlyList<SelfOrderRow>> WaitingAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var now = clock.UtcNow;
        var since = (await SelfOrderHandler.ReadSettingsAsync(appSettings, cancellationToken)).UnpaidSince(now);
        return (await orders.ListWaitingAsync(actor.DeviceId, cancellationToken))
            .Where(o => o.TenantId == actor.TenantId && o.PlacedAt > since)
            .OrderBy(o => o.PlacedAt).ThenBy(o => o.Number)
            .Select(o => new SelfOrderRow(o.Id, o.Code, o.Name, o.OrderType, o.SourceName, o.ItemCount, o.Total.Amount, o.PlacedAt,
                Math.Max(0, (int)(now - o.PlacedAt).TotalMinutes)))
            .ToList();
    }

    /// <summary>The order's cart for the till, which prices it again. The order stays on the list until it is paid or removed.</summary>
    public async Task<CartInput> OpenAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var order = await LoadAsync(actor, orderId, cancellationToken);
        if (order.Status != SelfOrderStatus.Waiting)
        {
            throw new ValidationException($"Order {order.Code} is no longer waiting.");
        }

        var cart = JsonSerializer.Deserialize<CartInput>(order.CartJson, SelfOrderHandler.Json) ?? CartInput.Empty;
        return cart with { SelfOrderId = order.Id };
    }

    /// <summary>The customer changed their mind or left.</summary>
    public async Task RemoveAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var order = await LoadAsync(actor, orderId, ct);
            Rule(() => order.Remove(actor.UserId, clock.UtcNow));
            await auditLog.AppendAsync(new AuditEntry("selforder.removed", "self_order", order.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
                null, AuditJson.Of(new { order = order.Code, total = order.Total.Amount })), ct);
        }, cancellationToken);
        signal.RaiseOrders();
    }

    /// <summary>Takes all unpaid orders off the list, for when someone played with the kiosk. Returns how many.</summary>
    /// <param name="except">The order that is open in the cart now.</param>
    public async Task<int> RemoveAllAsync(Guid? except = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var removed = 0;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var all = (await orders.ListWaitingAsync(actor.DeviceId, ct)).Where(o => o.TenantId == actor.TenantId && o.Id != except).ToList();
            removed = all.Count;
            if (removed == 0)
            {
                return;
            }

            foreach (var order in all)
            {
                Rule(() => order.Remove(actor.UserId, clock.UtcNow));
            }

            await auditLog.AppendAsync(new AuditEntry("selforder.removed_all", "device", actor.DeviceId, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { orders = all.Select(o => o.Code), total = all.Sum(o => o.Total.Amount) })), ct);
        }, cancellationToken);
        signal.RaiseOrders();
        return removed;
    }

    /// <summary>Kiosks and phones take no orders for half an hour, or again from now. The cashier may do this; orders on the list stay.</summary>
    public async Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        await SaveAsync(actor, s => s with { PausedUntil = paused ? clock.UtcNow + PauseTime : null }, paused ? "selforder.paused" : "selforder.resumed",
            actor.DeviceId, null, cancellationToken);
    }

    // ---- Set-up ----
    /// <summary>How long an unpaid order stays on the list.</summary>
    public async Task SetUnpaidMinutesAsync(int minutes, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        if (minutes is < SelfOrderTillSettings.MinUnpaidMinutes or > SelfOrderTillSettings.MaxUnpaidMinutes)
        {
            throw new ValidationException($"Choose {SelfOrderTillSettings.MinUnpaidMinutes} to {SelfOrderTillSettings.MaxUnpaidMinutes} minutes.");
        }

        await SaveAsync(actor, s => s with { UnpaidMinutes = minutes }, "selforder.time_limit", actor.DeviceId, $"{minutes} minutes", cancellationToken);
    }

    public async Task<SelfOrderTillSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        _ = authorization.RequireSignedIn();
        return await SelfOrderHandler.ReadSettingsAsync(appSettings, cancellationToken);
    }

    public async Task SetEnabledAsync(bool enabled, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        if (enabled)
        {
            await licences.EnsureFeatureAsync(PlanFeatures.FastFood, cancellationToken);
        }

        await SaveAsync(actor, s => s with { Enabled = enabled }, enabled ? "selforder.on" : "selforder.off", actor.DeviceId, null, cancellationToken);
    }

    // ---- The menu on customers' phones ----
    /// <summary>The store's name, for the poster.</summary>
    public async Task<string> StoreNameAsync(CancellationToken cancellationToken = default) =>
        (await tenants.GetAsync(authorization.RequireSignedIn().TenantId, cancellationToken))?.Name ?? "Our store";

    /// <summary>On or off. The QR code stays the same, so a printed one works again after switching it on.</summary>
    public async Task SetPhonesEnabledAsync(bool enabled, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        if (enabled)
        {
            await licences.EnsureFeatureAsync(PlanFeatures.FastFood, cancellationToken);
        }

        await SavePhonesAsync(actor, p => p with { Enabled = enabled }, enabled ? "selforder.phones.on" : "selforder.phones.off", cancellationToken);
    }

    /// <summary>The menu also opens over the internet, through the server. The till needs internet and a cloud account then.</summary>
    public async Task SetPhonesOnlineAsync(bool online, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        await SavePhonesAsync(actor, p => p with { Online = online }, online ? "selforder.phones.internet_on" : "selforder.phones.internet_off", cancellationToken);
    }

    /// <summary>Every QR code printed before stops working at once.</summary>
    public async Task NewPhoneCodeAsync(Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        await SavePhonesAsync(actor, p => p with { Token = NewPhoneToken(), Address = null }, "selforder.phones.new_code", cancellationToken);
    }

    /// <summary>The Wi-Fi customers join, for the poster. Everyone who sees the poster can read it.</summary>
    public async Task SavePhoneWifiAsync(string? name, string? password, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        password = name is null || string.IsNullOrEmpty(password) ? null : password;
        if (name is { Length: > 32 } || password is { Length: < 8 or > 63 })
        {
            throw new ValidationException("A Wi-Fi name has at most 32 characters, and a password 8 to 63.");
        }

        await SavePhonesAsync(actor, p => p with { WifiName = name, WifiPassword = password }, "selforder.phones.wifi", cancellationToken);
    }

    /// <summary>The address on the QR code that was just printed, to warn when the till's address changes.</summary>
    public async Task RememberPhoneAddressAsync(string address, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        await SavePhonesAsync(actor, p => p with { Address = address }, "selforder.phones.printed", cancellationToken);
    }

    private Task SavePhonesAsync(Actor actor, Func<PhoneMenuSettings, PhoneMenuSettings> change, string action, CancellationToken cancellationToken) =>
        SaveAsync(actor, s => s with { Phones = change(s.Phones ?? new PhoneMenuSettings(false, NewPhoneToken())) }, action, actor.DeviceId, null, cancellationToken);

    /// <summary>95 random bits, short enough for a QR code that a phone reads from a distance.</summary>
    private static string NewPhoneToken() => RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789", 16);

    /// <summary>A code for one new kiosk. It replaces the code before it.</summary>
    public async Task<PairingCode> NewPairingCodeAsync(Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        var settings = await SelfOrderHandler.ReadSettingsAsync(appSettings, cancellationToken);
        return !settings.Enabled ? throw new ValidationException("Turn self-ordering on first.")
            : settings.Kiosks.Count >= SelfOrderHandler.MaxKiosks ? throw new ValidationException($"At most {SelfOrderHandler.MaxKiosks} kiosks. Remove one first.")
            : await Task.Run(() => pairing.New(actor), cancellationToken); // making its key takes a moment
    }

    /// <summary>The kiosk's key stops working at once.</summary>
    public async Task RemoveKioskAsync(Guid kioskId, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        var kiosk = (await SelfOrderHandler.ReadSettingsAsync(appSettings, cancellationToken)).Kiosks.FirstOrDefault(k => k.Id == kioskId)
                    ?? throw new ValidationException("Kiosk not found.");
        await SaveAsync(actor, s => s with { Kiosks = s.Kiosks.Where(k => k.Id != kioskId).ToList() }, "selforder.kiosk.removed", kioskId, kiosk.Name,
            cancellationToken);
    }

    private async Task SaveAsync(Actor actor, Func<SelfOrderTillSettings, SelfOrderTillSettings> change, string action, Guid entityId, string? name,
        CancellationToken cancellationToken)
    {
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var after = change(await SelfOrderHandler.ReadSettingsAsync(appSettings, ct));
            await appSettings.SetAsync(AppSettingKeys.SelfOrderTill, JsonSerializer.Serialize(after, SelfOrderHandler.Json), ct);
            await auditLog.AppendAsync(new AuditEntry(action, "kiosk", entityId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
                null, AuditJson.Of(new { name, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        signal.RaiseSettings();
    }

    private async Task<SelfOrder> LoadAsync(Actor actor, Guid id, CancellationToken ct) =>
        await orders.GetAsync(id, ct) is { } o && o.TenantId == actor.TenantId && o.DeviceId == actor.DeviceId ? o
            : throw new ValidationException("Order not found.");

    private static void Rule(Action change)
    {
        try
        {
            change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
