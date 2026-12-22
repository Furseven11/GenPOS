using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Inventory;

/// <summary>
/// Device side of the transfer download (Sprint 13): shows here what the other store (or another device of this store) did.
/// It never changes stock: each device records only its own movements.
/// </summary>
public sealed class StockTransferApplier(IStockTransferRepository transfers, IAppSettingsRepository settings, IClock clock)
{
    public const string SentKind = "transfer_sent";
    public const string EntryKind = "transfer_entry";

    /// <returns>Null when done, or why it has to wait.</returns>
    public async Task<string?> ApplyAsync(SyncChangeDto change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Kind == SentKind)
        {
            var sent = change.Payload.Deserialize<TransferSentPayload>(TransferEntryPayload.Json)!;
            if (await transfers.GetAsync(sent.Id, ct) is null)
            {
                transfers.Add(sent.ToTransfer(clock.UtcNow));
            }

            return null;
        }

        var payload = change.Payload.Deserialize<TransferEntryPayload>(TransferEntryPayload.Json)!;
        if (await transfers.GetAsync(payload.TransferId, ct) is not { } transfer)
        {
            return "The stock transfer it belongs to has not arrived yet.";
        }

        var entry = payload.ToEntry();
        if (entry.Type == StockTransferEntryType.Cancellation
            && await settings.GetAsync(AppSettingKeys.CurrentDeviceId, ct) is { } own && Guid.TryParse(own, out var device) && device == transfer.FromDeviceId)
        {
            // The server agreed, but this device puts the goods back itself: the cancellation counts here only when it is
            // recorded with its stock. If the app closed in between, tapping Cancel again finishes it.
            return null;
        }

        transfer.Apply(entry, clock.UtcNow);
        return null;
    }
}
