using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Inventory;

public sealed record TransferStore(Guid Id, string Name);

/// <param name="Incoming">Coming to this store (otherwise this store sent it).</param>
public sealed record StockTransferRow(Guid Id, string? Number, bool Incoming, string OtherStore, StockTransferStatus Status,
    StockTransferProblem Problem, int Items, DateTimeOffset Date, bool NeedsAction);

/// <param name="ValueOnTheWay">Null unless the user may see costs. Goods this store sent that are not settled yet.</param>
/// <param name="LostThisYear">Null unless the user may see costs. Losses this store carried since January 1.</param>
public sealed record StockTransferList(IReadOnlyList<StockTransferRow> Rows, int ToReceive, int ToSettle, decimal? ValueOnTheWay, decimal? LostThisYear);

public sealed record StockTransferLineView(int LineNumber, Guid ProductId, Guid UnitId, string Name, string Sku, string UnitCode, decimal UnitSize,
    string BaseUnitCode, decimal Sent, decimal Received, decimal PutBack, decimal Lost, decimal Open, decimal? UnitCost,
    IReadOnlyList<string>? Serials = null, IReadOnlyList<string>? SerialsOpen = null)
{
    /// <summary>"2 SACK (50 KG)": the unit the sender chose, and base units when that differs.</summary>
    public string Text(decimal quantityInBase) => StockTransferQueries.QuantityText(quantityInBase, UnitSize, UnitCode, BaseUnitCode);
}

public sealed record StockTransferEntryView(Guid Id, StockTransferEntryType Type, DateTimeOffset OccurredAt, string? UserName, bool MoreComing,
    string? Note, bool IsReversed, bool CanReverse, string Quantities);

public sealed record StockTransferView(Guid Id, string? Number, bool Incoming, Guid ToBranchId, string FromStore, string ToStore,
    StockTransferStatus Status, StockTransferProblem Problem, string? Notes, DateTimeOffset CreatedAt, DateTimeOffset? SentAt, string? SentByName,
    decimal? Value, bool CanReceive, bool CanCancel, bool CanSettle, bool CanPutBack, IReadOnlyList<StockTransferLineView> Lines,
    IReadOnlyList<StockTransferEntryView> Entries, Domain.Catalog.BusinessArea? Area = null);

/// <summary>Transfers for the screens, the Home notice and the printed slip. Costs only for inventory.costs.view.</summary>
public sealed class StockTransferQueries(
    IAuthorizationService authorization,
    IStockTransferRepository transfers,
    IBranchRepository branches,
    IBusinessProfileRepository profiles,
    InventoryQueries inventory,
    Abstractions.IClock clock)
{
    public const string SlipTitle = "STOCK TRANSFER";
    public const string SlipNote = "STOCK TRANSFER BETWEEN BRANCHES, NOT A SALE";
    private const int MaxRows = 1000;

    /// <summary>The other open stores of the business; empty with one store, and then the app shows no transfers.</summary>
    public async Task<IReadOnlyList<TransferStore>> OtherStoresAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await branches.ListAsync(actor.TenantId, cancellationToken))
            .Where(b => b.Id != actor.BranchId && b.Status == BranchStatus.Active)
            .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(b => new TransferStore(b.Id, b.Name))
            .ToList();
    }

    public async Task<StockTransferList> ListAsync(bool openOnly, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var list = await transfers.ListAsync(actor.BranchId, openOnly, MaxRows, cancellationToken);
        var rows = list.Select(t => Row(t, actor)).ToList();
        decimal? onTheWay = null, lost = null;
        if (await inventory.CanSeeCostsAsync(cancellationToken))
        {
            var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
            var yearStart = StoreTime.Bounds(new DateOnly(StoreTime.Day(clock.UtcNow, zone).Year, 1, 1), zone).From;
            var sent = list.Where(t => t.FromBranchId == actor.BranchId).ToList();
            onTheWay = sent.Sum(t => t.ValueOpen.Amount);
            lost = openOnly
                ? null
                : sent.Sum(t => t.Entries.Where(e => e.Type == StockTransferEntryType.Loss && e.OccurredAt >= yearStart).SelectMany(e => e.Lines)
                    .Sum(l => l.QuantityInBase.Value * t.Lines.First(x => x.LineNumber == l.LineNumber).UnitCost.Amount));
        }

        return new StockTransferList(rows, rows.Count(r => r.Incoming && r.NeedsAction), rows.Count(r => !r.Incoming && r.NeedsAction), onTheWay, lost);
    }

    /// <summary>Transfers this store still has to receive, for Home and before a stock count. Asks for no permission: it is only a number.</summary>
    public async Task<int> ToReceiveAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await transfers.ListAsync(actor.BranchId, openOnly: true, MaxRows, cancellationToken)).Count(t => Expected(t, actor));
    }

    public async Task<StockTransferView> GetAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        var (t, actor) = await LoadAsync(transferId, cancellationToken);
        var costs = await inventory.CanSeeCostsAsync(cancellationToken);
        var incoming = t.ToBranchId == actor.BranchId;
        var mine = t.FromBranchId == actor.BranchId;
        var lines = t.Lines.OrderBy(l => l.LineNumber).Select(l => new StockTransferLineView(l.LineNumber, l.ProductId, l.UnitId, l.ProductName, l.Sku,
            l.UnitCode, l.UnitSize.Value, l.BaseUnitCode, l.QuantityInBase.Value, l.Received.Value, l.PutBack.Value, l.Lost.Value, l.Open.Value,
            costs ? l.UnitCost.Amount : null, l.Serials, t.SerialsOpen(l.LineNumber))).ToList();
        var entries = t.Entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).Select(e => new StockTransferEntryView(e.Id, e.Type, e.OccurredAt, e.UserName,
            e.MoreComing, e.Note, t.IsReversed(e),
            e.Type == StockTransferEntryType.Receipt && t.Problem != StockTransferProblem.None && !t.IsReversed(e) && e.DeviceId == actor.DeviceId,
            e.Lines.Count == 0
                ? e.Type == StockTransferEntryType.Receipt ? "Nothing arrived" : string.Empty
                : string.Join(", ", e.Lines.Select(l => lines.First(x => x.LineNumber == l.LineNumber) is var x
                    ? $"{x.Text(l.QuantityInBase.Value)} {x.Name}" : string.Empty)))).ToList();
        return new StockTransferView(t.Id, t.Number, incoming, t.ToBranchId, t.FromStoreName, t.ToStoreName, t.Status, t.Problem, t.Notes, t.CreatedAt,
            t.SentAt, t.SentByName, costs && !t.IsDraft ? t.ValueSent.Amount : null,
            CanReceive: incoming && t.CanReceive,
            CanCancel: mine && t.Status == StockTransferStatus.OnTheWay && t.Entries.Count == 0 && t.FromDeviceId == actor.DeviceId,
            CanSettle: mine && t.Status == StockTransferStatus.Difference,
            CanPutBack: mine && t.Status == StockTransferStatus.Difference && t.FromDeviceId == actor.DeviceId,
            lines, entries, t.Area);
    }

    /// <summary>The paper that goes with the goods: quantities only, no costs, with room for two signatures.</summary>
    public async Task<ReceiptDocument> SlipAsync(Guid transferId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var (t, actor) = await LoadAsync(transferId, cancellationToken);
        if (t.IsDraft)
        {
            throw new ValidationException("Send the transfer first, then print its slip.");
        }

        var business = (await profiles.GetByTenantAsync(actor.TenantId, cancellationToken))?.DisplayName ?? t.FromStoreName;
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        return Slip(business, t, StoreTime.ToLocal(t.SentAt!.Value, zone), width);
    }

    internal static ReceiptDocument Slip(string business, StockTransfer t, DateTimeOffset sentLocal, PaperWidth width)
    {
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine(business, ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine(SlipTitle, ReceiptAlignment.Center, Bold: true, DoubleSize: true),
            new ReceiptTextLine(SlipNote, ReceiptAlignment.Center, Bold: true),
        };
        if (t.Status == StockTransferStatus.Cancelled)
        {
            lines.Add(new ReceiptTextLine("CANCELLED", ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("No.", t.Number ?? string.Empty));
        lines.Add(new ReceiptColumnsLine("Sent", sentLocal.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptColumnsLine("From", t.FromStoreName));
        lines.Add(new ReceiptColumnsLine("To", t.ToStoreName, Bold: true));
        if (t.SentByName is not null)
        {
            lines.Add(new ReceiptColumnsLine("Prepared by", t.SentByName));
        }

        if (t.Notes is not null)
        {
            lines.Add(new ReceiptTextLine("Notes: " + t.Notes));
        }

        lines.Add(new ReceiptSeparatorLine());
        foreach (var l in t.Lines.OrderBy(l => l.LineNumber))
        {
            lines.Add(new ReceiptColumnsLine(l.ProductName, QuantityText(l.QuantityInBase.Value, l.UnitSize.Value, l.UnitCode, l.BaseUnitCode,
                CultureInfo.InvariantCulture)));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Items", t.Lines.Count.ToString(CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptFeedLine());
        lines.Add(new ReceiptTextLine("Released by: ____________________"));
        lines.Add(new ReceiptFeedLine());
        lines.Add(new ReceiptTextLine("Received by: ____________________"));
        lines.Add(new ReceiptFeedLine());
        lines.Add(new ReceiptTextLine("Date and time: __________________"));
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    public static string StatusText(StockTransferStatus status) => status switch
    {
        StockTransferStatus.Draft => "Draft",
        StockTransferStatus.OnTheWay => "On the way",
        StockTransferStatus.PartlyReceived => "Partly received",
        StockTransferStatus.Difference => "Goods missing",
        StockTransferStatus.Completed => "Received",
        _ => "Cancelled",
    };

    public static string QuantityText(decimal quantityInBase, decimal unitSize, string unitCode, string baseUnitCode, IFormatProvider? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var inUnit = (quantityInBase / unitSize).ToString("#,##0.###", culture);
        return unitCode == baseUnitCode ? $"{inUnit} {unitCode}" : $"{inUnit} {unitCode} ({quantityInBase.ToString("#,##0.###", culture)} {baseUnitCode})";
    }

    private static bool Expected(StockTransfer t, Actor actor) =>
        t.ToBranchId == actor.BranchId && t.Status is StockTransferStatus.OnTheWay or StockTransferStatus.PartlyReceived;

    private static StockTransferRow Row(StockTransfer t, Actor actor)
    {
        var incoming = t.ToBranchId == actor.BranchId;
        var action = incoming
            ? Expected(t, actor) || (t.Problem != StockTransferProblem.None)
            : t.Status is StockTransferStatus.Draft or StockTransferStatus.Difference;
        return new StockTransferRow(t.Id, t.Number, incoming, incoming ? t.FromStoreName : t.ToStoreName, t.Status, t.Problem, t.Lines.Count,
            t.SentAt ?? t.UpdatedAt, action);
    }

    private async Task<(StockTransfer Transfer, Actor Actor)> LoadAsync(Guid id, CancellationToken ct)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, ct);
        var t = await transfers.GetAsync(id, ct);
        return t is not null && t.TenantId == actor.TenantId && (t.FromBranchId == actor.BranchId || t.ToBranchId == actor.BranchId)
            ? (t, actor)
            : throw new ValidationException("Transfer not found.");
    }
}
