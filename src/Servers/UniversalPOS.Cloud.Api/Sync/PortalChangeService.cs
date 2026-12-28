using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Cloud.Api.Sync;

/// <summary>Keeps the line for changes made on the owner portal open while the API runs (docs/SPRINT-23.md).</summary>
internal sealed class PortalChangeService(PortalChangeListener listener) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => listener.RunAsync(stoppingToken);
}
