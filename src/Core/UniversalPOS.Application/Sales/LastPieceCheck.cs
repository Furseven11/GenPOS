using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>An item is out of stock or in another till's sale. The till shows why and may go on with <c>SellAnyway</c>.</summary>
public sealed class LastPieceException : ValidationException
{
    public LastPieceException(string message) : base(message) { }

    public LastPieceException(string message, Exception innerException) : base(message, innerException) { }

    public LastPieceException() { }
}

/// <param name="Text">For the cart line, in plain words.</param>
/// <param name="Stops">Paying needs a yes and the right <see cref="Permissions.SalesLastPiece"/>.</param>
public sealed record LastPieceNote(Guid ProductId, string Name, string Text, bool Stops);

/// <param name="Asked">Products the store's decider was asked about.</param>
public sealed record LastPieceOutcome(IReadOnlyList<LastPieceNote> Notes, IReadOnlySet<Guid> Asked)
{
    public static LastPieceOutcome None { get; } = new([], new HashSet<Guid>());

    public bool Stops => Notes.Any(n => n.Stops);
}

/// <summary>
/// This device's side of the talk with the decider: one question at a time, the newest cart counts, and pieces sold here stay on the
/// list until the server has the sale.
/// </summary>
public sealed class LastPieceDesk(IServiceScopeFactory scopes, TimeProvider time, ILogger<LastPieceDesk> logger) : IDisposable
{
    /// <summary>A cashier never waits longer than this; then the till counts as offline.</summary>
    public static readonly TimeSpan LongestAsk = TimeSpan.FromSeconds(3);

    /// <summary>After a question without an answer the next ones are not tried for a moment, so paying doesn't wait again and again.</summary>
    public static readonly TimeSpan OfflinePause = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, SoldPiece> _sold = [];
    private long _newest;
    private bool _holding;
    private long _failedAt;

    /// <summary>The last message sent on the side; tests wait for it.</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    /// <param name="paying">A sale waits for the answer: always asked, also when the cart on the screen changed meanwhile.</param>
    /// <returns>No answer in time: null. Skipped: a newer question of this till took its place.</returns>
    internal async Task<(StockHoldResponse? Answer, bool Skipped)> AskAsync(ILastPieceDecider decider, IReadOnlyList<StockHoldItem> items, bool paying, CancellationToken ct,
        Guid? storeOrder = null)
    {
        var mine = Interlocked.Increment(ref _newest);
        if (Interlocked.Read(ref _failedAt) is not 0 and var failed && time.GetElapsedTime(failed) < OfflinePause)
        {
            return (null, false);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(LongestAsk);
        try
        {
            await _gate.WaitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, false);
        }

        try
        {
            if (!paying && mine != Interlocked.Read(ref _newest))
            {
                return (null, true); // the newer question is right behind; never bring back an older cart
            }

            List<SoldPiece> sold;
            lock (_lock)
            {
                sold = _sold.Values.TakeLast(StockHoldRequest.MaxSold).ToList();
            }

            _holding |= items.Count > 0;
            var answer = await decider.HoldAsync(new StockHoldRequest(items, sold, storeOrder), limit.Token);
            _holding = items.Count > 0;
            Interlocked.Exchange(ref _failedAt, 0);
            lock (_lock)
            {
                foreach (var id in answer.Filed)
                {
                    _sold.Remove(id);
                }
            }

            return (answer, false);
        }
        catch (Exception ex) when (ex is CloudRequestException { StatusCode: not 404 } || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            Interlocked.Exchange(ref _failedAt, Math.Max(1, time.GetTimestamp()));
            return (null, false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The cart holds nothing that is almost out any more: lets the other tills have it. Nobody waits for this.</summary>
    internal void LetGo()
    {
        if (_holding)
        {
            SendAside();
        }
    }

    internal void Sold(IEnumerable<SoldPiece> pieces)
    {
        lock (_lock)
        {
            foreach (var piece in pieces)
            {
                _sold[piece.MovementId] = piece;
            }
        }

        SendAside();
    }

    private void SendAside() => Settled = Task.Run(async () =>
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<ILastPieceDecider>() is { } decider)
            {
                await AskAsync(decider, [], paying: false, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogInformation(ex, "Could not let go of held pieces; they end by themselves");
        }
    });

    public void Dispose() => _gate.Dispose();
}

/// <summary>
/// The last-piece check at the till (docs/SPRINT-21.md). Off unless the store turned it on. Only items that this sale would leave almost
/// out are asked about, so normal sales never wait. Without an answer the till goes on alone, as the store chose.
/// </summary>
public sealed class LastPieceCheck(
    IAuthorizationService authorization,
    IAppSettingsRepository settings,
    IStockRepository stock,
    LastPieceDesk desk,
    StoreOrders.StoreHolds storeHolds,
    IDeviceCredentialVault? vault = null,
    ILastPieceDecider? decider = null)
{
    /// <summary>For the cart on the screen; call it after every change, also when the cart is empty.</summary>
    /// <param name="storeOrder">The QR order the cart came from: what it holds is for this cart.</param>
    public async Task<LastPieceOutcome> WatchCartAsync(PricedCart? cart, CancellationToken cancellationToken = default, Guid? storeOrder = null)
    {
        var actor = authorization.RequireSignedIn();
        return await CheckAsync(actor, storeOrder, (cart?.Lines ?? []).GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityInBase)), Names(cart),
            cart?.Places ?? new Dictionary<Guid, Domain.Catalog.BusinessArea>(), paying: false, cancellationToken);
    }

    internal Task<LastPieceOutcome> BeforeSaleAsync(Actor actor, IReadOnlyList<SaleLineDraft> lines, IReadOnlyDictionary<Guid, BusinessArea> places,
        Guid? storeOrder, CancellationToken ct)
    {
        var goods = lines.Where(l => l.TracksStock).ToList();
        return CheckAsync(actor, storeOrder, goods.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityInBase.Value)),
            goods.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First().Name), places, paying: true, ct);
    }

    /// <summary>After the sale is saved: the server counts its pieces as gone until the sale itself arrives there.</summary>
    internal void Sold(LastPieceOutcome outcome, IEnumerable<StockMovement> movements)
    {
        if (outcome.Asked.Count > 0)
        {
            desk.Sold(movements.Where(m => outcome.Asked.Contains(m.ProductId) && m.QuantityDelta.Value < 0)
                .Select(m => new SoldPiece(m.Id, m.ProductId, -m.QuantityDelta.Value, m.Area.ToString())));
        }
    }

    private async Task<LastPieceOutcome> CheckAsync(Actor actor, Guid? storeOrder, Dictionary<Guid, decimal> wanted, IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, BusinessArea> places, bool paying, CancellationToken ct)
    {
        var rules = decider is null ? LastPieceRules.Off : await LastPieceSettingsHandler.ReadAsync(settings, ct);
        if (!rules.Enabled || decider is null || vault is null || await vault.GetAsync(ct) is null)
        {
            return LastPieceOutcome.None;
        }

        // An item without any stock record is not counted by this store, so it can't run out.
        var onHand = wanted.Count == 0 ? [] : (await stock.ListAtAsync(actor.BranchId, places, ct)).ToDictionary(b => b.Key, b => b.Value.OnHand.Value);
        var held = onHand.Count == 0 ? null : await storeHolds.ReadAsync(actor.DeviceId, storeOrder, ct);
        var almostOut = wanted.Where(w => w.Value > 0 && onHand.TryGetValue(w.Key, out var have) && have - held!.GetValueOrDefault((w.Key, places[w.Key])) - w.Value < rules.AlmostOut)
            .Take(StockHoldRequest.MaxItems).Select(w => new StockHoldItem(w.Key, w.Value, places[w.Key].ToString())).ToList();
        if (almostOut.Count == 0)
        {
            desk.LetGo();
            return LastPieceOutcome.None;
        }

        StockHoldResponse? answer;
        bool skipped;
        try
        {
            (answer, skipped) = await desk.AskAsync(decider, almostOut, paying, ct, storeOrder);
        }
        catch (CloudRequestException ex) when (ex.StatusCode == 404)
        {
            return LastPieceOutcome.None; // a server from before the check
        }

        if (skipped)
        {
            return LastPieceOutcome.None;
        }

        var asked = almostOut.Select(i => i.ProductId).ToHashSet();
        if (answer is null)
        {
            return new LastPieceOutcome(almostOut.Select(i => new LastPieceNote(i.ProductId, names[i.ProductId],
                $"This counter is offline and shows {Number(onHand[i.ProductId])} left. Another counter may be selling it too.",
                rules.OfflineNeedsManager)).ToList(), asked);
        }

        var answers = answer.Items.ToDictionary(a => a.ProductId);
        return new LastPieceOutcome(almostOut.Where(i => answers.TryGetValue(i.ProductId, out var a) && a.Available < i.Quantity)
            .Select(i => new LastPieceNote(i.ProductId, names[i.ProductId], Why(answers[i.ProductId]), true)).ToList(), asked);
    }

    private static string Why(StockHoldAnswer a) => (a.Available, a.HeldByOthers) switch
    {
        ( <= 0, > 0) => $"The last piece is being sold on {a.HeldBy}.",
        (_, > 0) => $"Only {Number(a.Available)} left. {Number(a.HeldByOthers)} more being sold on {a.HeldBy}.",
        ( <= 0, _) => "None left in the branch's stock.",
        _ => $"Only {Number(a.Available)} left in the branch's stock.",
    };

    private static Dictionary<Guid, string> Names(PricedCart? cart) => (cart?.Lines ?? []).GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First().Name);

    private static string Number(decimal value) => value.ToString("#,##0.###", CultureInfo.InvariantCulture);
}
