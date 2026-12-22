using UniversalPOS.Application.Sync;

namespace UniversalPOS.Cloud.Api.Sync;

/// <summary>
/// Runs the inbox processor in the background (Sprint 10): every few seconds, or straight away again while there is a
/// backlog. Errors are logged and retried on the next round; they never stop the API.
/// </summary>
internal sealed class InboxProcessingService(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<InboxProcessingService> logger)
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
                await Task.Delay(idle, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }
}
