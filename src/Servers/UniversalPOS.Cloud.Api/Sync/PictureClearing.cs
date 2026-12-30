using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Cloud.Api.Sync;

/// <summary>Takes product pictures off the server once the counters have them (docs/SPRINT-42.md).</summary>
internal sealed class PictureClearing(IServiceScopeFactory scopes, IPictureShelf shelf, ILogger<PictureClearing> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RoundAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    private async Task RoundAsync(CancellationToken ct)
    {
        try
        {
            foreach (var tenant in shelf.Tenants())
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ITenantScope>().Enter(tenant);
                await scope.ServiceProvider.GetRequiredService<PictureSyncHandler>().ClearAsync(tenant, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Clearing product pictures failed; retrying on the next round");
        }
    }
}
