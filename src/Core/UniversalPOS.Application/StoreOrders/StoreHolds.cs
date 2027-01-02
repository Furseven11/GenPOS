using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.StoreOrders;

/// <summary>Pieces set aside for accepted QR orders (docs/SPRINT-48.md). The counter that got the orders knows them itself; the others know them from the server.</summary>
public sealed class StoreHolds(IAppSettingsRepository settings, IStoreOrderRepository orders, IClock clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Null on a device whose server never told about QR orders.</summary>
    public async Task<StoreOrderTillState?> StateAsync(CancellationToken cancellationToken = default) =>
        await settings.GetAsync(AppSettingKeys.StoreOrders, cancellationToken) is { Length: > 0 } json ? JsonSerializer.Deserialize<StoreOrderTillState>(json, Json) : null;

    internal Task SaveAsync(StoreOrderTillState state, CancellationToken ct) => settings.SetAsync(AppSettingKeys.StoreOrders, JsonSerializer.Serialize(state, Json), ct);

    /// <summary>What the server says now. A pause is this counter's own and stays.</summary>
    /// <returns>Whether the rules changed and whether the held pieces did.</returns>
    internal async Task<(bool Rules, bool Held)> UpdateAsync(StoreOrderRulesDto rules, IReadOnlyList<StoreHoldDto> held, CancellationToken ct)
    {
        var before = await StateAsync(ct);
        var (newRules, newHeld) = (before?.Rules != rules, before is null ? held.Count > 0 : !before.Held.SequenceEqual(held));
        if (newRules || newHeld)
        {
            await SaveAsync(new StoreOrderTillState(rules, held, before?.PausedUntil), ct);
        }

        return (newRules, newHeld);
    }

    /// <summary>Base units set aside now, per product and service.</summary>
    /// <param name="except">The order that is being paid: its own pieces are for it.</param>
    public async Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Area), decimal>> ReadAsync(Guid deviceId, Guid? except = null, CancellationToken cancellationToken = default)
    {
        if (await StateAsync(cancellationToken) is not { } state)
        {
            return new Dictionary<(Guid, BusinessArea), decimal>();
        }

        var now = clock.UtcNow;
        var own = await OwnAsync(deviceId, now, cancellationToken);
        var all = own.Count > 0 || state.IsOrderingCounter(deviceId) ? own : state.Held;
        return all.Where(h => h.Until > now && h.OrderId != except && Enum.TryParse<BusinessArea>(h.Area, out _))
            .GroupBy(h => (h.ProductId, Enum.Parse<BusinessArea>(h.Area))).ToDictionary(g => g.Key, g => g.Sum(h => h.Quantity));
    }

    /// <summary>What the accepted orders on this device hold.</summary>
    internal async Task<IReadOnlyList<StoreHoldDto>> OwnAsync(Guid deviceId, DateTimeOffset now, CancellationToken ct) =>
        (await orders.ListOpenAsync(deviceId, ct)).Where(o => o.Status == StoreOrderStatus.Held && o.HeldUntil > now).SelectMany(o => o.Lines.Where(l => l.Counted)
            .GroupBy(l => (l.ProductId, l.Area)).Select(g => new StoreHoldDto(o.Id, g.Key.ProductId, g.Key.Area.ToString(), g.Sum(l => l.InBase), o.HeldUntil!.Value)))
        .Take(StoreHoldsRequest.MaxHolds).ToList();
}
