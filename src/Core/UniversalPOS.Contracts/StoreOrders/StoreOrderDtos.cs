using System.Text.Json;

using UniversalPOS.Contracts.SelfOrdering;

namespace UniversalPOS.Contracts.StoreOrders;

/// <summary><c>POST /api/storeorders/till</c>: the ordering counter of a branch brings its answers and waits for what customers want (docs/SPRINT-48.md).</summary>
/// <param name="Paused">The cashier takes no new orders now, so the branch is not offered to customers.</param>
public sealed record StoreTillPollRequest(IReadOnlyList<PhoneAnswerDto> Answers, bool Paused);

/// <summary>Something an accepted order holds.</summary>
/// <param name="Quantity">In the product's base unit.</param>
public sealed record StoreHoldDto(Guid OrderId, Guid ProductId, string Area, decimal Quantity, DateTimeOffset Until);

/// <summary>Body of <c>PUT /api/storeorders/holds</c>: everything this counter's accepted orders hold now. It takes the place of the list before.</summary>
public sealed record StoreHoldsRequest(IReadOnlyList<StoreHoldDto> Holds)
{
    public const int MaxHolds = 2_000;
}

/// <summary>What all counters of a branch know about its QR orders.</summary>
/// <param name="CounterId">The counter that gets the orders; null while they are off.</param>
/// <param name="OpensAt">Orders from, in minutes after midnight at the branch.</param>
public sealed record StoreOrderRulesDto(Guid? CounterId, int OpensAt, int ClosesAt, int HoldMinutes, int AnswerMinutes, int MaxWaiting);

/// <summary>What the server sends along with a customer's order.</summary>
/// <param name="Poster">The name of the poster whose link was used, for the staff.</param>
public sealed record StoreOrderSent(JsonElement Order, string Poster);

/// <param name="Link">The secret of the customer's own page of this order.</param>
public sealed record StoreOrderTaken(string Code, string Link);
