using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 21: who may sell a piece that another till holds (the rest runs against a real server in the Api tests).</summary>
public sealed partial class SalesTests
{
    /// <summary>A store where another till has every last piece.</summary>
    private sealed class HeldElsewhere : ILastPieceDecider
    {
        public Task<StockHoldResponse> HoldAsync(StockHoldRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StockHoldResponse(request.Items.Select(i => new StockHoldAnswer(i.ProductId, 0, 1, "Till 2")).ToList(), []));

        public Task<LastPieceRules> SetRulesAsync(SetLastPieceRulesRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private CheckoutHandler CheckoutWith(ILastPieceDecider decider)
    {
        var sp = _app.Services.CreateScope().ServiceProvider;
        var desk = new LastPieceDesk(_app.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<LastPieceDesk>.Instance);
        return ActivatorUtilities.CreateInstance<CheckoutHandler>(sp, new LastPieceCheck(sp.GetRequiredService<IAuthorizationService>(),
            sp.GetRequiredService<IAppSettingsRepository>(), sp.GetRequiredService<IStockRepository>(), desk, sp.GetRequiredService<StoreOrders.StoreHolds>(), sp.GetRequiredService<IDeviceCredentialVault>(), decider));
    }

    [Fact]
    public async Task A_cashier_needs_a_yes_and_a_manager_to_sell_a_piece_the_other_till_holds()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var sale = new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]);
        _app.Cloud.Stored = new StoredDeviceCredential(Guid.NewGuid(), "refresh", DateTimeOffset.UtcNow.AddDays(1));
        void CheckBelow(decimal almostOut) => Store.Settings[AppSettingKeys.StockRules] =
            System.Text.Json.JsonSerializer.Serialize(new LastPieceRules(true, almostOut, false), System.Text.Json.JsonSerializerOptions.Web);
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var checkout = CheckoutWith(new HeldElsewhere());
        CheckBelow(5);
        await checkout.CompleteAsync(sale); // 9 of 10 stay: plenty, so nobody is asked
        var before = Store.Sales.Count;
        CheckBelow(20);

        (await Should.ThrowAsync<LastPieceException>(() => checkout.CompleteAsync(sale))).Message.ShouldContain("Till 2");
        (await Should.ThrowAsync<ApprovalRequiredException>(() => checkout.CompleteAsync(sale with { SellAnyway = true })))
            .Permission.ShouldBe(Permissions.SalesLastPiece);
        Store.Sales.Count.ShouldBe(before);

        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SalesLastPiece, "mara", ManagerPin);
        await checkout.CompleteAsync(sale with { SellAnyway = true, ApprovalId = grant.Id });
        Store.Sales.Count.ShouldBe(before + 1);
    }
}
