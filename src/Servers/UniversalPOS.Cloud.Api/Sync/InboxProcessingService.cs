using UniversalPOS.Application.Sync;

namespace UniversalPOS.Cloud.Api.Sync;

/// <summary>Starts the next round at once when a device has uploaded, so the store's other tills don't wait for the timer.</summary>
public sealed class InboxWake : IDisposable
{
    private readonly SemaphoreSlim _uploads = new(0, 1);

    public void Wake()
    {
        try
        {
            _uploads.Release();
        }
        catch (SemaphoreFullException)
        {
            // a round is already due
        }
    }

    /// <summary>Until <see cref="Wake"/>, or at most <paramref name="longest"/>.</summary>
    public async Task WaitAsync(TimeSpan longest, CancellationToken ct)
    {
        try
        {
            await _uploads.WaitAsync(longest, ct);
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    public void Dispose() => _uploads.Dispose();
}

/// <summary>
/// Runs the inbox processor in the background (Sprint 10): every few seconds, or straight away again while there is a
/// backlog. Errors are logged and retried on the next round; they never stop the API.
/// </summary>
internal sealed class InboxProcessingService(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<InboxProcessingService> logger, InboxWake wake)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var idle = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Sync:ProcessEverySeconds", 5), 1, 300));
        while (!stoppingToken.IsCancellationRequested)
        {
            var handled = 0;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                handled = await scope.ServiceProvider.GetRequiredService<SyncInboxProcessor>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Inbox processing round failed; retrying on the next round");
            }

            if (handled < SyncInboxProcessor.BatchSize)
            {
                await wake.WaitAsync(idle, stoppingToken);
            }
        }
    }
}
