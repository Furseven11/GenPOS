using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using UniversalPOS.Application.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>
/// The portal and the API are two programs. After a change on the portal PostgreSQL tells the API which account (and store) has
/// something new, so waiting tills fetch it at once (docs/SPRINT-23.md). It carries ids only, never data, and a missed message is
/// covered by the tills' own sync every 2 minutes.
/// </summary>
internal static class PortalChanges
{
    public const string Channel = "tm_portal_changes";

    /// <summary>Inside the transaction of the change: it is sent when that is saved, and not at all when it isn't.</summary>
    /// <param name="stockOf">The store whose stock changed; null for products, prices and people of the whole business.</param>
    public static Task NotifyAsync(CloudDbContext db, Guid tenantId, Guid? stockOf, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_notify({Channel}, {$"{tenantId:N} {stockOf:N}"})", ct);
}

/// <summary>The API's side: listens on its own connection and passes each message to the waiting tills.</summary>
public sealed class PortalChangeListener(string connectionString, StoreChangeSignal signal, ILogger<PortalChangeListener> logger)
{
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(10);

    public async Task RunAsync(CancellationToken ct)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { KeepAlive = 30, Pooling = false }.ConnectionString;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(settings);
                connection.Notification += (_, e) => Pass(e.Payload);
                await connection.OpenAsync(ct);
                await using (var listen = new NpgsqlCommand("LISTEN " + PortalChanges.Channel, connection))
                {
                    await listen.ExecuteNonQueryAsync(ct);
                }

                while (true)
                {
                    await connection.WaitAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is NpgsqlException or IOException or TimeoutException)
            {
                logger.LogWarning(ex, "Lost the line for portal changes; trying again. Tills still sync every 2 minutes");
            }

            try
            {
                await Task.Delay(Retry, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Pass(string payload)
    {
        var parts = payload.Split(' ');
        if (parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var tenant))
        {
            var store = Guid.TryParseExact(parts[1], "N", out var id) ? id : (Guid?)null;
            signal.Notify(tenant, store is { } s ? [s] : [], store is null);
        }
    }
}
