namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

/// <summary>
/// The app's own queue for writing (docs/SPRINT-20.md). SQLite lets one transaction write at a time and wakes the others in no
/// particular order, so a sale could wait behind a whole download. Here the people at the till always go before downloads. It only
/// decides the order: after <see cref="LongestWait"/> work goes on, and SQLite's own lock still protects the data.
/// </summary>
internal sealed class WriteGate
{
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly LinkedList<TaskCompletionSource<bool>> _people = new();
    private readonly LinkedList<TaskCompletionSource<bool>> _downloads = new();
    private bool _busy;

    /// <returns>Dispose it when the transaction has ended.</returns>
    public async Task<IDisposable> EnterAsync(bool low, CancellationToken cancellationToken)
    {
        LinkedListNode<TaskCompletionSource<bool>> place;
        lock (_lock)
        {
            if (!_busy)
            {
                _busy = true;
                return new Pass(this);
            }

            place = (low ? _downloads : _people).AddLast(new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        try
        {
            await place.Value.Task.WaitAsync(LongestWait, cancellationToken);
            return new Pass(this);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            bool gotIt;
            lock (_lock)
            {
                gotIt = place.List is null; // it was our turn at the very same moment
                place.List?.Remove(place);
            }

            if (ex is TimeoutException)
            {
                return gotIt ? new Pass(this) : new Pass(null);
            }

            if (gotIt)
            {
                Leave();
            }

            throw;
        }
    }

    private void Leave()
    {
        lock (_lock)
        {
            var next = _people.First ?? _downloads.First;
            if (next is null)
            {
                _busy = false;
                return;
            }

            next.List!.Remove(next);
            next.Value.SetResult(true);
        }
    }

    private sealed class Pass(WriteGate? gate) : IDisposable
    {
        private WriteGate? _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Leave();
    }
}
