using System.Text.Json;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Inventory;

public static class StockTransferEvents
{
    /// <summary>The goods left. Sent by the sending store.</summary>
    public const string Sent = "inventory.transfer.sent";

    /// <summary>Received, taken back, put back, lost or cancelled; <see cref="TransferEntryPayload.Type"/> says which.</summary>
    public const string Entry = "inventory.transfer.entry";
}

public sealed record TransferMovementPayload(Guid Id, Guid ProductId, string Type, decimal QuantityDelta, Guid UnitId, decimal QuantityEntered,
    decimal UnitCost, DateTimeOffset OccurredAt, string? Area = null)
{
    public static TransferMovementPayload From(StockMovement m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return new(m.Id, m.ProductId, m.Type.ToString(), m.QuantityDelta.Value, m.UnitId, m.QuantityEntered.Value, m.UnitCost.Amount, m.OccurredAt, m.Area.ToString());
    }
}

public sealed record TransferLinePayload(int LineNumber, Guid ProductId, string Sku, string ProductName, Guid UnitId, string UnitCode,
    decimal UnitSize, string BaseUnitCode, decimal QuantityInBase, decimal UnitCost, IReadOnlyList<string>? Serials = null);

/// <param name="BranchId">The sending store (every record carries the store of the device that sent it).</param>
public sealed record TransferSentPayload(Guid Id, Guid TenantId, Guid BranchId, Guid DeviceId, Guid ToBranchId, string FromStoreName,
    string ToStoreName, string Number, string? Notes, DateTimeOffset SentAt, Guid SentBy, string? SentByName, Guid? ApprovedBy,
    IReadOnlyList<TransferLinePayload> Lines, IReadOnlyList<TransferMovementPayload>? Movements = null,
    string? Area = null)
{
    public static TransferSentPayload From(StockTransfer t, IEnumerable<StockMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(t);
        return new(t.Id, t.TenantId, t.FromBranchId, t.FromDeviceId, t.ToBranchId, t.FromStoreName, t.ToStoreName, t.Number!, t.Notes,
            t.SentAt!.Value, t.SentBy!.Value, t.SentByName, t.ApprovedBy,
            t.Lines.Select(l => new TransferLinePayload(l.LineNumber, l.ProductId, l.Sku, l.ProductName, l.UnitId, l.UnitCode, l.UnitSize.Value,
                l.BaseUnitCode, l.QuantityInBase.Value, l.UnitCost.Amount, l.Serials.Count == 0 ? null : l.Serials)).ToList(),
            movements.Select(TransferMovementPayload.From).ToList(), t.Area?.ToString());
    }

    /// <summary>The same transfer on another device or on the server, without its entries.</summary>
    public StockTransfer ToTransfer(DateTimeOffset now)
    {
        var sentAt = SentAt.ToUniversalTime();
        var transfer = new StockTransfer(Id, TenantId, BranchId, DeviceId, sentAt, SentBy);
        var ordered = Lines.OrderBy(l => l.LineNumber).ToList();
        transfer.SetDraft(ToBranchId, FromStoreName, ToStoreName, Notes, ordered.Select(l => new StockTransferLine(l.ProductId, l.Sku, l.ProductName,
            l.UnitId, l.UnitCode, new Quantity(l.UnitSize), l.BaseUnitCode, new Quantity(l.QuantityInBase), Money.Zero, l.Serials)), now,
            Enum.TryParse<Domain.Catalog.BusinessArea>(Area, out var area) && Domain.Catalog.ServiceRules.IsOne(area) ? area : null);
        transfer.MarkSent(Number, transfer.Lines.ToDictionary(l => l.LineNumber, l => new Money(ordered[l.LineNumber - 1].UnitCost)), sentAt, SentBy,
            SentByName, ApprovedBy);
        return transfer;
    }
}

public sealed record TransferEntryLinePayload(int LineNumber, decimal QuantityInBase, IReadOnlyList<string>? Serials = null);

/// <param name="Id">The entry's own id; <paramref name="TransferId"/> is the transfer it belongs to.</param>
public sealed record TransferEntryPayload(Guid Id, Guid TransferId, Guid TenantId, Guid BranchId, Guid DeviceId, string Type, bool MoreComing,
    Guid? ReversalOfId, string? Note, DateTimeOffset OccurredAt, Guid UserId, string? UserName, Guid? ApprovedBy,
    IReadOnlyList<TransferEntryLinePayload> Lines, IReadOnlyList<TransferMovementPayload>? Movements = null)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static TransferEntryPayload From(StockTransfer t, StockTransferEntry e, IEnumerable<StockMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(e);
        return new(e.Id, t.Id, t.TenantId, e.BranchId, e.DeviceId, e.Type.ToString(), e.MoreComing, e.ReversalOfId, e.Note, e.OccurredAt, e.UserId,
            e.UserName, e.ApprovedBy, e.Lines.Select(l => new TransferEntryLinePayload(l.LineNumber, l.QuantityInBase.Value,
                l.Serials.Count == 0 ? null : l.Serials)).ToList(),
            movements.Select(TransferMovementPayload.From).ToList());
    }

    public StockTransferEntry ToEntry() => new(Id, Enum.Parse<StockTransferEntryType>(Type), BranchId, DeviceId, UserId, UserName, ApprovedBy,
        MoreComing, ReversalOfId, Note, OccurredAt.ToUniversalTime(),
        (Lines ?? []).Select(l => new StockTransferEntryLine(l.LineNumber, new Quantity(l.QuantityInBase), l.Serials)));
}
