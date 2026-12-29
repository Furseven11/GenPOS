using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Two online tills never both sell the last piece (docs/SPRINT-21.md): real devices, real API, real PostgreSQL.</summary>
public sealed partial class DeviceToCloudTests
{
    private static Task RulesAsync(ServiceProvider till, bool on, decimal almostOut = 5m, bool offlineNeedsManager = false) =>
        In(till, sp => sp.GetRequiredService<LastPieceSettingsHandler>().SaveAsync(new SaveLastPieceCommand(on, almostOut, offlineNeedsManager)));

    private static Task<LastPieceOutcome> CartAsync(ServiceProvider till, Guid product, Guid unit, decimal quantity) => In(till, async sp =>
        await sp.GetRequiredService<LastPieceCheck>().WatchCartAsync(quantity == 0 ? null
            : await sp.GetRequiredService<TillService>().PriceAsync(new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, quantity)]))));

    private static async Task OpenShiftAsync(ServiceProvider till) => await In(till, sp => sp.GetRequiredService<ShiftHandler>().OpenAsync(new OpenShiftCommand(1000m)));

    private static async Task<Guid> PayAsync(ServiceProvider till, Guid product, Guid unit, decimal quantity, bool sellAnyway = false)
    {
        var id = await In(till, async sp => (await sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, quantity)]), [new TenderInput("CASH", 100_000m)], SellAnyway: sellAnyway))).SaleId);
        await SettledAsync(till);
        return id;
    }

    /// <summary>The message after a sale or an emptied cart goes out on the side.</summary>
    private static Task SettledAsync(ServiceProvider till) => till.GetRequiredService<LastPieceDesk>().Settled;

    private async Task<(ServiceProvider A, ServiceProvider B, Guid Item, Guid Unit, Guid Branch)> TwoTillsAsync(string prefix, decimal stock)
    {
        var (a, code, ids) = await LinkedBusinessAsync(prefix);
        var (item, unit) = await NewStockItemAsync(a, "700001");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await StockAsync(a, StockDocumentType.Delivery, item, unit, stock, 10m);
        await SyncAllAsync(a, b);
        await OpenShiftAsync(a);
        await OpenShiftAsync(b);
        return (a, b, item, unit, ids.BranchId);
    }

    [Fact]
    public async Task The_check_is_off_until_the_store_turns_it_on_and_then_every_till_follows()
    {
        var (a, b, item, unit, branch) = await TwoTillsAsync("LA", 1m);
        (await CartAsync(a, item, unit, 1m)).ShouldBe(LastPieceOutcome.None);
        await PayAsync(a, item, unit, 1m);
        await PayAsync(b, item, unit, 1m);
        await SyncAllAsync(a, b);
        (await StockOfAsync(a))[item].OnHand.ShouldBe(-1m);

        await RulesAsync(a, true, 3m, true);
        (await SyncOf(b).SyncNowAsync()).Error.ShouldBeNull();
        (await In(b, sp => sp.GetRequiredService<LastPieceSettingsHandler>().GetAsync())).ShouldBe(new LastPieceSettings(new LastPieceRules(true, 3m, true), true));
        (await CartAsync(b, item, unit, 1m)).Notes.Single().ShouldSatisfyAllConditions(n => n.Stops.ShouldBeTrue(), n => n.Text.ShouldContain("None left"));
        await RulesAsync(b, false);
        (await CartAsync(b, item, unit, 1m)).ShouldBe(LastPieceOutcome.None);
        (await CountAsync("SELECT COUNT(*) FROM sync.stock_rules WHERE branch_id = @id AND NOT last_piece_on", branch)).ShouldBe(1);
    }

    [Fact]
    public async Task The_till_that_punches_first_gets_the_last_piece()
    {
        var (a, b, item, unit, branch) = await TwoTillsAsync("LB", 1m);
        await RulesAsync(a, true);
        await SyncAllAsync(a, b);

        (await CartAsync(a, item, unit, 1m)).Notes.ShouldBeEmpty();
        var other = await CartAsync(b, item, unit, 1m);
        other.Stops.ShouldBeTrue();
        other.Notes.Single().Text.ShouldStartWith("The last piece is being sold on ");
        (await Should.ThrowAsync<LastPieceException>(() => PayAsync(b, item, unit, 1m))).Message.ShouldContain("The last piece is being sold on ");
        (await CartAsync(a, item, unit, 1m)).Notes.ShouldBeEmpty(); // asking again keeps it

        // The first till empties its cart: free for the other one.
        await CartAsync(a, item, unit, 0m);
        await SettledAsync(a);
        (await CartAsync(b, item, unit, 1m)).Notes.ShouldBeEmpty();
        await PayAsync(b, item, unit, 1m);

        // Sold, but the sale is not on the server yet: still gone for the first till.
        (await CartAsync(a, item, unit, 1m)).Stops.ShouldBeTrue();
        await SyncAllAsync(a, b);
        (await CartAsync(a, item, unit, 1m)).Notes.Single().Text.ShouldContain("None left");

        // The person sees it on the shelf and has the right to go on.
        await PayAsync(a, item, unit, 1m, sellAnyway: true);
        await SyncAllAsync(a, b);
        await ShouldAgreeAsync(branch, a, b);
        (await StockOfAsync(b))[item].OnHand.ShouldBe(-1m);
    }

    [Fact]
    public async Task Paying_at_the_same_moment_sells_each_last_piece_once()
    {
        var (a, b, item, unit, branch) = await TwoTillsAsync("LC", 1m);
        await RulesAsync(a, true);
        await SyncAllAsync(a, b);
        for (var round = 0; round < 8; round++)
        {
            var results = await Task.WhenAll(new[] { a, b }.Select(async till =>
            {
                try
                {
                    await PayAsync(till, item, unit, 1m);
                    return 1;
                }
                catch (LastPieceException)
                {
                    return 0;
                }
            }));
            results.Sum().ShouldBe(1, $"round {round}");
            await SyncAllAsync(a, b);
            (await StockOfAsync(a))[item].OnHand.ShouldBe(0m);
            await StockAsync(round % 2 == 0 ? a : b, StockDocumentType.Delivery, item, unit, 1m, 10m);
            await SyncAllAsync(a, b);
        }

        await ShouldAgreeAsync(branch, a, b);
    }

    [Fact]
    public async Task A_sold_piece_counts_once_before_and_after_its_sale_arrives()
    {
        var (a, b, item, unit, branch) = await TwoTillsAsync("LD", 3m);
        await RulesAsync(a, true);
        await SyncAllAsync(a, b);
        await PayAsync(a, item, unit, 1m); // not uploaded yet
        (await CountAsync("SELECT COUNT(*) FROM sync.stock_holds WHERE branch_id = @id", branch)).ShouldBe(1);
        (await CartAsync(b, item, unit, 3m)).Notes.Single().Text.ShouldBe("Only 2 left in the branch's stock.");

        // Filed now, and the first till says nothing more: 3 - 1, never 3 - 1 - 1.
        (await SyncOf(a).SyncNowAsync()).Error.ShouldBeNull();
        await ProcessInboxAsync();
        (await CartAsync(b, item, unit, 3m)).Notes.Single().Text.ShouldBe("Only 2 left in the branch's stock.");
        (await CartAsync(a, item, unit, 1m)).Notes.Single().Text.ShouldStartWith("The last piece is being sold on Till ben"); // both are in its cart

        // A forgotten cart ends by itself.
        await using (var db = new Infrastructure.Postgres.Persistence.CloudDbContext(UniversalPOS.TestSupport.CloudTestDatabase.CloudOptions(factory.ConnectionString)))
        {
            (await db.StockHolds.AsNoTracking().Where(h => h.BranchId == branch).SingleAsync()).ExpiresAt.ShouldBeInRange(DateTimeOffset.UtcNow.AddMinutes(4), DateTimeOffset.UtcNow.AddMinutes(6));
            await db.StockHolds.Where(h => h.BranchId == branch).ExecuteUpdateAsync(s => s.SetProperty(h => h.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        }

        (await CartAsync(a, item, unit, 1m)).Notes.ShouldBeEmpty();
        await CartAsync(a, item, unit, 0m);
        await SettledAsync(a);
        (await CountAsync("SELECT COUNT(*) FROM sync.stock_holds WHERE branch_id = @id", branch)).ShouldBe(0);
    }

    [Fact]
    public async Task Without_internet_the_till_warns_and_sells_or_asks_for_a_manager()
    {
        var (a, b, item, unit, branch) = await TwoTillsAsync("LE", 6m);
        await RulesAsync(a, true);
        await SyncAllAsync(a, b);
        Internet(b, false);

        // Enough left: nothing is asked and nothing is said.
        (await CartAsync(b, item, unit, 1m)).ShouldBe(LastPieceOutcome.None);
        var warned = await CartAsync(b, item, unit, 2m);
        warned.Stops.ShouldBeFalse();
        warned.Notes.Single().Text.ShouldContain("offline");
        await PayAsync(b, item, unit, 2m);
        Internet(b, true);
        await RulesAsync(a, true, 5m, offlineNeedsManager: true);
        await SyncAllAsync(a, b);
        Internet(b, false);
        (await Should.ThrowAsync<LastPieceException>(() => PayAsync(b, item, unit, 1m))).Message.ShouldContain("offline");
        await PayAsync(b, item, unit, 1m, sellAnyway: true);
        Internet(b, true);
        await SyncAllAsync(a, b);
        await ShouldAgreeAsync(branch, a, b);
        (await StockOfAsync(a))[item].OnHand.ShouldBe(3m);
    }

    [Fact]
    public async Task Another_business_and_a_blocked_till_get_nothing_and_wrong_lists_are_refused()
    {
        var (a, b, item, unit, _) = await TwoTillsAsync("LF", 1m);
        var (stranger, _, _) = await LinkedBusinessAsync("LG");
        await RulesAsync(a, true);
        await SyncAllAsync(a, b);
        await CartAsync(a, item, unit, 1m);

        var foreign = stranger.GetRequiredService<ILastPieceDecider>();
        (await foreign.HoldAsync(new StockHoldRequest([new StockHoldItem(item, 1m)], []))).Items.ShouldBeEmpty();
        (await CartAsync(a, item, unit, 1m)).Notes.ShouldBeEmpty();
        (await stranger.GetRequiredService<ICloudStockApi>().PullAsync(0, 10)).Rules.ShouldBe(LastPieceRules.Off);
        foreach (var bad in new[]
                 {
                     new StockHoldRequest([new StockHoldItem(item, 0m)], []), new StockHoldRequest([new StockHoldItem(item, 1m), new StockHoldItem(item, 1m)], []),
                     new StockHoldRequest([], [new SoldPiece(Guid.Empty, item, 1m)]), new StockHoldRequest(null!, []),
                 })
        {
            (await Should.ThrowAsync<CloudRequestException>(() => foreign.HoldAsync(bad))).StatusCode.ShouldBe(400);
        }

        await BlockAsync((await In(b, sp => sp.GetRequiredService<LocalDbContext>().Devices.AsNoTracking().OrderByDescending(d => d.CreatedAt).FirstAsync())).Id);
        (await Should.ThrowAsync<CloudRequestException>(() => b.GetRequiredService<ILastPieceDecider>().HoldAsync(new StockHoldRequest([], [])))).StatusCode.ShouldBe(401);
    }
}
