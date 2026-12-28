using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>Read side of the server's stock log, always for one store (docs/SPRINT-20.md).</summary>
public interface ICloudStockLog
{
    Task<StockPullResponse> AfterAsync(Guid tenantId, Guid branchId, long after, int max, CancellationToken cancellationToken = default);

    Task<StockTotalsResponse> TotalsAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>The store's other devices that may still upload.</summary>
    Task<IReadOnlyList<StoreTillDto>> OtherTillsAsync(Guid tenantId, Guid branchId, Guid deviceId, CancellationToken cancellationToken = default);
}

/// <summary>Who gets the last piece, decided for one store (docs/SPRINT-21.md).</summary>
public interface ICloudStockHolds
{
    /// <summary>A forgotten cart lets go of its pieces after this time. A till asks again when it pays, so a slow sale loses nothing.</summary>
    static readonly TimeSpan CartTime = TimeSpan.FromMinutes(5);

    /// <summary>A sold piece counts until its sale is filed; this only clears up after a till that never came back.</summary>
    static readonly TimeSpan SoldTime = TimeSpan.FromHours(24);

    Task<StockHoldResponse> HoldAsync(Guid tenantId, Guid branchId, Guid deviceId, StockHoldRequest request, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<LastPieceRules> SetRulesAsync(Guid tenantId, Guid branchId, Guid deviceId, SetLastPieceRulesRequest request, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>
/// Tells waiting tills that something new was filed (docs/SPRINT-20.md). In memory and without data: it only says "fetch". A
/// restart, or a missed message, is covered by the tills' own sync every 2 minutes. One API process serves all tills.
/// </summary>
public sealed class StoreChangeSignal
{
    /// <summary>How long a till's question waits. Shorter than what proxies on the way allow.</summary>
    public static readonly TimeSpan WaitTime = TimeSpan.FromSeconds(20);

    private readonly string _process = Guid.NewGuid().ToString("N")[..8];
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Account> _accounts = [];

    private sealed class Account
    {
        public long Other;
        public readonly Dictionary<Guid, long> Stock = [];
        public TaskCompletionSource Changed = New();

        public static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <param name="stockOf">Stores whose stock changed.</param>
    /// <param name="other">Products, prices, people, transfers … of the business changed.</param>
    public void Notify(Guid tenantId, IReadOnlyCollection<Guid> stockOf, bool other)
    {
        ArgumentNullException.ThrowIfNull(stockOf);
        if (stockOf.Count == 0 && !other)
        {
            return;
        }

        TaskCompletionSource changed;
        lock (_lock)
        {
            var account = Get(tenantId);
            foreach (var branch in stockOf)
            {
                account.Stock[branch] = account.Stock.GetValueOrDefault(branch) + 1;
            }

            account.Other += other ? 1 : 0;
            changed = account.Changed;
            account.Changed = Account.New();
        }

        changed.TrySetResult();
    }

    /// <summary>Answers at once when <paramref name="token"/> is not the newest, else when something changes or the time is up.</summary>
    public async Task<ChangesResponse> WaitAsync(Guid tenantId, Guid branchId, string? token, TimeSpan wait, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(wait);
        while (true)
        {
            string now;
            bool stock, other;
            Task changed;
            lock (_lock)
            {
                var account = Get(tenantId);
                var stockVersion = account.Stock.GetValueOrDefault(branchId);
                now = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{_process}.{stockVersion}.{account.Other}");
                var had = (token ?? string.Empty).Split('.');
                var known = had.Length == 3 && had[0] == _process;
                stock = !known || had[1] != stockVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
                other = !known || had[2] != account.Other.ToString(System.Globalization.CultureInfo.InvariantCulture);
                changed = account.Changed.Task;
            }

            if (stock || other)
            {
                return new ChangesResponse(now, stock, other);
            }

            try
            {
                await changed.WaitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new ChangesResponse(now, false, false);
            }
        }
    }

    private Account Get(Guid tenantId)
    {
        if (!_accounts.TryGetValue(tenantId, out var account))
        {
            _accounts[tenantId] = account = new Account();
        }

        return account;
    }
}
