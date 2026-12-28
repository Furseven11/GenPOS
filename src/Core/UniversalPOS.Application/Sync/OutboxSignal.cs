namespace UniversalPOS.Application.Sync;

/// <summary>Raised after a save that has something to upload, so it goes up right away instead of with the next 2-minute run.</summary>
public sealed class OutboxSignal : IDisposable
{
    private readonly SemaphoreSlim _waiting = new(0, 1);

    public void Raise()
    {
        try
        {
            _waiting.Release();
        }
        catch (SemaphoreFullException)
        {
            // already raised
        }
    }

    public Task WaitAsync(CancellationToken cancellationToken) => _waiting.WaitAsync(cancellationToken);

    public void Dispose() => _waiting.Dispose();
}
