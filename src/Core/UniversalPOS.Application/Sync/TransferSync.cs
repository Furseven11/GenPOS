using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Sync;

/// <summary>One row of the server's transfer log: the goods left (<see cref="StockTransferApplier.SentKind"/>), or something happened to them.</summary>
/// <param name="Id">The transfer's id for "sent", otherwise the entry's id.</param>
/// <param name="EntryType">Null for "sent".</param>
public sealed record CloudTransferEvent(Guid Id, Guid TransferId, Guid TenantId, Guid FromBranchId, Guid ToBranchId, string Kind, string? EntryType,
    Guid DeviceId, string PayloadJson, DateTimeOffset OccurredAt, DateTimeOffset ReceivedAt);

public sealed record CloudTransferHeader(Guid Id, Guid FromBranchId, Guid ToBranchId, Guid FromDeviceId);

/// <param name="Refused">The other store has received it.</param>
/// <param name="EntryId">The cancellation on record: the new one, or the first one when asked again.</param>
public sealed record CancelGrant(bool Refused, Guid EntryId);

/// <summary>The server's append-only log of stock transfers (<c>sync.transfer_events</c>, Sprint 13).</summary>
public interface ICloudTransferStore
{
    Task<CloudTransferHeader?> HeaderAsync(Guid tenantId, Guid transferId, CancellationToken cancellationToken = default);

    /// <summary>Adds the event once; the same id again changes nothing.</summary>
    Task AppendAsync(CloudTransferEvent row, CancellationToken cancellationToken = default);

    /// <summary>Changes of the transfers <paramref name="branchId"/> sends or receives, in log order.</summary>
    Task<IReadOnlyList<MasterChange>> AfterAsync(Guid tenantId, Guid branchId, long after, int max, CancellationToken cancellationToken = default);

    /// <summary>Adds the cancellation unless a receipt is on record or waiting in the inbox; one transaction.</summary>
    Task<CancelGrant> CancelAsync(CloudTransferEvent cancellation, CancellationToken cancellationToken = default);
}

/// <summary>The other store already has the goods, or this device may not cancel. The message is shown on the device.</summary>
public sealed class CancelTransferException(string message) : Exception(message);

/// <summary>Server side of transfers between stores. Business and store always come from the device's token.</summary>
public sealed class TransferSyncHandler(ICloudTransferStore store, IClock clock)
{
    public const string Stream = "transfers";

    public async Task<PullResponse> PullAsync(Guid tenantId, Guid branchId, long after, int max, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(max, 1, PullMasterHandler.MaxPage);
        var rows = await store.AfterAsync(tenantId, branchId, Math.Max(0, after), take + 1, cancellationToken);
        var page = rows.Take(take).ToList();
        var changes = page.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            return new SyncChangeDto(r.Seq, r.Kind, r.Id, r.RowVersion, doc.RootElement.Clone());
        }).ToList();
        return new PullResponse(Stream, page.Count == 0 ? Math.Max(0, after) : page[^1].Seq, rows.Count > take, changes);
    }

    /// <returns>Null when the server has not received the transfer.</returns>
    public async Task<CancelTransferResponse?> CancelAsync(Guid tenantId, Guid branchId, Guid deviceId, Guid transferId, CancelTransferRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var header = await store.HeaderAsync(tenantId, transferId, cancellationToken);
        if (header is null)
        {
            return null;
        }

        if (header.FromBranchId != branchId || header.FromDeviceId != deviceId)
        {
            throw new CancelTransferException("Only the device that sent this transfer can cancel it.");
        }

        var now = clock.UtcNow;
        var name = request.UserName is { Length: > 100 } longName ? longName[..100] : request.UserName;
        var payload = new TransferEntryPayload(request.EntryId, transferId, tenantId, branchId, deviceId, nameof(StockTransferEntryType.Cancellation), false,
            null, null, request.At.ToUniversalTime(), request.UserId, name, null, []);
        payload.ToEntry(); // the same checks as on the device
        var grant = await store.CancelAsync(new CloudTransferEvent(request.EntryId, transferId, tenantId, header.FromBranchId, header.ToBranchId,
            StockTransferApplier.EntryKind, payload.Type, deviceId, JsonSerializer.Serialize(payload, TransferEntryPayload.Json), payload.OccurredAt, now),
            cancellationToken);
        return grant.Refused
            ? throw new CancelTransferException("The other branch already received this transfer, so it can't be cancelled. Ask them to send the goods back.")
            : new CancelTransferResponse(grant.EntryId);
    }

    /// <summary>Files an uploaded transfer record. Returns null when filed, otherwise why it is set aside.</summary>
    internal async Task<string?> FileAsync(Abstractions.Sync.PendingInboxEvent e, Guid tenantId, Guid branchId, CancellationToken ct)
    {
        if (e.EventType == StockTransferEvents.Sent)
        {
            var sent = JsonSerializer.Deserialize<TransferSentPayload>(e.PayloadJson, TransferEntryPayload.Json)!;
            if (sent.BranchId != branchId || sent.DeviceId != e.SourceDeviceId)
            {
                return "A transfer is recorded by the device and branch that send it.";
            }

            if (Check(() => sent.ToTransfer(clock.UtcNow)) is { } wrong)
            {
                return wrong;
            }

            await store.AppendAsync(new CloudTransferEvent(sent.Id, sent.Id, tenantId, branchId, sent.ToBranchId, StockTransferApplier.SentKind, null,
                e.SourceDeviceId, e.PayloadJson, sent.SentAt.ToUniversalTime(), e.ReceivedAt), ct);
            return null;
        }

        var entry = JsonSerializer.Deserialize<TransferEntryPayload>(e.PayloadJson, TransferEntryPayload.Json)!;
        if (entry.BranchId != branchId || entry.DeviceId != e.SourceDeviceId)
        {
            return "The transfer record is from another device than the one that sent it.";
        }

        if (Check(() => entry.ToEntry()) is { } problem)
        {
            return problem;
        }

        if (await store.HeaderAsync(tenantId, entry.TransferId, ct) is not { } header)
        {
            return "The stock transfer this belongs to was not received.";
        }

        var byReceiver = entry.Type is nameof(StockTransferEntryType.Receipt) or nameof(StockTransferEntryType.ReceiptReversal);
        if (branchId != (byReceiver ? header.ToBranchId : header.FromBranchId))
        {
            return byReceiver ? "Only the receiving branch can receive this transfer." : "Only the sending branch can cancel or settle this transfer.";
        }

        await store.AppendAsync(new CloudTransferEvent(entry.Id, entry.TransferId, tenantId, header.FromBranchId, header.ToBranchId,
            StockTransferApplier.EntryKind, entry.Type, e.SourceDeviceId, e.PayloadJson, entry.OccurredAt.ToUniversalTime(), e.ReceivedAt), ct);
        return null;
    }

    private static string? Check(Action read)
    {
        try
        {
            read();
            return null;
        }
        catch (Exception ex) when (ex is Domain.Common.DomainException or ArgumentException or NullReferenceException)
        {
            return "Unreadable transfer: " + ex.Message;
        }
    }
}
