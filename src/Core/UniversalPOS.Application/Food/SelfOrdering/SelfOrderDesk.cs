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
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock,
    KioskPairing pairing,
    SelfOrderSignal signal)
{
    /// <summary>Orders waiting for payment, the longest waiting first.</summary>
    public async Task<IReadOnlyList<SelfOrderRow>> WaitingAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var now = clock.UtcNow;
        return (await orders.ListWaitingAsync(actor.DeviceId, cancellationToken))
            .Where(o => o.TenantId == actor.TenantId && o.PlacedAt > now - SelfOrderHandler.ExpiresAfter)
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

    // ---- Set-up ----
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

    /// <summary>A code for one new kiosk. It replaces the code before it.</summary>
    public async Task<PairingCode> NewPairingCodeAsync(Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        var settings = await SelfOrderHandler.ReadSettingsAsync(appSettings, cancellationToken);
        return !settings.Enabled ? throw new ValidationException("Turn self-ordering on first.")
            : settings.Kiosks.Count >= SelfOrderHandler.MaxKiosks ? throw new ValidationException($"At most {SelfOrderHandler.MaxKiosks} kiosks. Remove one first.")
            : pairing.New(actor);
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
