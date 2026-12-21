using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Server side (Sprint 10 Step 1): turns inbox events into cloud tables. Checks every event belongs to the tenant and
/// branch of the device that sent it; anything wrong or unreadable is parked with its reason and never blocks the rest.
/// Step 1 writes the sales table (completed and voided sales); other record types stay in the inbox as processed and
/// get their tables in Step 2, where the portal needs them.
/// </summary>
public sealed class SyncInboxProcessor(ICloudInboxProcessing store, IClock clock)
{
    public const int BatchSize = 200;

    /// <returns>How many inbox rows were handled (processed or parked).</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var pending = await store.NextPendingAsync(BatchSize, cancellationToken);
        foreach (var e in pending)
        {
            string? problem;
            try
            {
                problem = await ApplyAsync(e, cancellationToken);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                problem = $"Unreadable record: {ex.Message}";
            }

            if (problem is null)
            {
                await store.MarkProcessedAsync(e.Id, clock.UtcNow, cancellationToken);
            }
            else
            {
                await store.MarkParkedAsync(e.Id, problem, clock.UtcNow, cancellationToken);
            }
        }

        return pending.Count;
    }

    /// <returns>null when applied; otherwise why it was parked.</returns>
    private async Task<string?> ApplyAsync(PendingInboxEvent e, CancellationToken ct)
    {
        if (e.TenantId is not { } tenantId || e.BranchId is not { } branchId)
        {
            return "Received without a device scope (sent before Sprint 10); requeue after checking the device.";
        }

        using var doc = JsonDocument.Parse(e.PayloadJson);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return "The record is not a JSON object.";
        }

        // Tenant and branch come from the device's token; the record must agree with them.
        if (Guid(root, "tenantId") is { } payloadTenant && payloadTenant != tenantId)
        {
            return "The record belongs to another account than the device that sent it.";
        }

        if (Guid(root, "branchId") is { } payloadBranch && payloadBranch != branchId)
        {
            return "The record belongs to another store than the device that sent it.";
        }

        switch (e.EventType)
        {
            case SalesEvents.SaleCompleted:
                await store.UpsertSaleAsync(new CloudSaleRow(
                    Guid(root, "id") ?? e.AggregateId,
                    tenantId,
                    branchId,
                    Guid(root, "deviceId") ?? e.SourceDeviceId,
                    Guid(root, "userId"),
                    Text(root, "number") ?? string.Empty,
                    Text(root, "invoiceNumber"),
                    Time(root, "occurredAt") ?? e.OccurredAt,
                    Amount(root, "gross"),
                    Amount(root, "lineDiscounts") + Amount(root, "saleDiscount") + Amount(root, "specialDiscounts"),
                    Amount(root, "total"),
                    Amount(root, "vat"),
                    Text(root, "orderType"),
                    root.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array ? lines.GetArrayLength() : 0,
                    e.Id), ct);
                return null;

            case SalesEvents.SaleVoided:
                if (Guid(root, "saleId") is not { } saleId)
                {
                    return "The void does not say which sale it voids.";
                }

                await store.MarkSaleVoidedAsync(tenantId, saleId, Time(root, "occurredAt") ?? e.OccurredAt,
                    Text(root, "seriesNumber") ?? Text(root, "number"), ct);
                return null;

            default:
                return null; // kept in the inbox; its own table comes with the screen that needs it
        }
    }

    private static Guid? Guid(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetGuid(out var g) ? g : null;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal Amount(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;

    private static DateTimeOffset? Time(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var t) ? t.ToUniversalTime() : null;
}
