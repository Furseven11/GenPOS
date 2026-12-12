using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Inventory;

/// <param name="OpeningLines">Rows that give opening stock (posted as one opening stock document).</param>
/// <param name="Skipped">Products whose opening stock was ignored because they already have stock movements.</param>
/// <param name="Number">The opening stock document's number after an import.</param>
public sealed record StockCsvSummary(
    int OpeningLines,
    int ReorderLevels,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<CatalogImportIssue> Errors,
    string? Number = null)
{
    public bool HasStockColumns => OpeningLines + ReorderLevels + Skipped.Count + Errors.Count > 0;

    public bool CanImport => Errors.Count == 0 && OpeningLines + ReorderLevels > 0;
}

/// <summary>
/// The optional stock columns of the catalog CSV (docs/CATALOG-CSV.md): <c>opening_qty</c> and <c>opening_cost</c> in the row's
/// unit, and <c>reorder_level</c> in the base unit. Runs after the catalog part, in its own transaction; opening stock is only
/// taken for products with no stock movements at this store, so importing the same file again is safe.
/// </summary>
public sealed class StockCsvImporter(
    IAuthorizationService authorization,
    IProductRepository products,
    IUnitRepository units,
    IStockRepository stock,
    InventoryHandler inventory,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public static readonly IReadOnlyList<string> Columns = ["opening_qty", "opening_cost", "reorder_level"];

    /// <summary>Checks the stock columns. Products that the catalog part would create are reported as unknown until it ran.</summary>
    public async Task<StockCsvSummary> PreviewAsync(string csv, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await PlanAsync(actor, csv, cancellationToken)).Summary;
    }

    public async Task<StockCsvSummary> ImportAsync(string csv, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var plan = await PlanAsync(actor, csv, cancellationToken);
        if (!plan.Summary.CanImport)
        {
            return plan.Summary;
        }

        if (plan.Opening.Count > 0)
        {
            actor = await authorization.EnsureAsync(Permissions.InventoryReceive, approvalId, cancellationToken);
        }

        if (plan.Reorder.Count > 0)
        {
            var adjust = await authorization.EnsureAsync(Permissions.InventoryAdjust, plan.Opening.Count > 0 ? null : approvalId,
                cancellationToken);
            actor = actor with { ApprovedBy = actor.ApprovedBy ?? adjust.ApprovedBy };
        }

        var now = clock.UtcNow;
        StockDocument? opening = null;
        if (plan.Opening.Count > 0)
        {
            opening = Rule(() =>
            {
                var d = new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, StockDocumentType.Opening, now, actor.UserId);
                d.SetHeader(null, null, null, "Imported from CSV", now);
                d.ReplaceLines(plan.Opening, now);
                return d;
            });
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (opening is not null)
            {
                await inventory.PostNewAsync(actor, opening, ct);
            }

            foreach (var (productId, level) in plan.Reorder)
            {
                var balance = await stock.GetBalanceAsync(actor.BranchId, productId, ct);
                if (balance is null)
                {
                    balance = new StockBalance(ids.NewId(), actor.TenantId, actor.BranchId, productId, now);
                    stock.Add(balance);
                }

                Rule(() => balance.SetReorderLevel(new Quantity(level), now));
                await outbox.EnqueueAsync(InventoryEvents.ReorderLevelSet, "stock_balance", balance.Id,
                    new { balance.Id, balance.TenantId, balance.BranchId, balance.ProductId, ReorderLevel = balance.ReorderLevel.Value, balance.RowVersion },
                    ct);
            }

            if (plan.Reorder.Count > 0)
            {
                await auditLog.AppendAsync(new AuditEntry("stock.reorder_levels_imported", "stock_balance", actor.BranchId, actor.TenantId,
                    actor.BranchId, actor.DeviceId, actor.UserId, null,
                    AuditJson.Of(new { count = plan.Reorder.Count, approvedBy = actor.ApprovedBy })), ct);
            }
        }, cancellationToken);
        return plan.Summary with { Number = opening?.Number };
    }

    private sealed record Plan(StockCsvSummary Summary, List<StockDocumentLine> Opening, List<(Guid ProductId, decimal Level)> Reorder);

    private async Task<Plan> PlanAsync(Actor actor, string csv, CancellationToken ct)
    {
        var errors = new List<CatalogImportIssue>();
        var skipped = new List<string>();
        var opening = new List<StockDocumentLine>();
        var reorder = new List<(Guid, decimal)>();
        var records = string.IsNullOrWhiteSpace(csv) ? [] : Csv.Parse(csv);
        if (records.Count < 2)
        {
            return new Plan(new StockCsvSummary(0, 0, skipped, errors), opening, reorder);
        }

        var header = records[0].Fields.Select(h => h.Trim().ToLowerInvariant()).ToList();
        if (!Columns.Any(header.Contains))
        {
            return new Plan(new StockCsvSummary(0, 0, skipped, errors), opening, reorder);
        }

        var unitByCode = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Code, StringComparer.OrdinalIgnoreCase);
        var openingProducts = new HashSet<Guid>();
        var reorderProducts = new HashSet<Guid>();
        foreach (var (line, fields) in records.Skip(1))
        {
            string Get(string column)
            {
                var i = header.IndexOf(column);
                return i >= 0 && i < fields.Count ? fields[i].Trim() : string.Empty;
            }

            var qtyText = Get("opening_qty");
            var costText = Get("opening_cost");
            var reorderText = Get("reorder_level");
            if (qtyText.Length == 0 && costText.Length == 0 && reorderText.Length == 0)
            {
                continue;
            }

            var skuText = Get("sku");
            void Error(string message)
            {
                if (errors.Count < CatalogCsvHandler.MaxErrors)
                {
                    errors.Add(new CatalogImportIssue(line, skuText, message));
                }
            }

            Product? product;
            try
            {
                product = await products.GetBySkuAsync(actor.TenantId, CatalogText.Sku(skuText), ct);
            }
            catch (DomainException ex)
            {
                Error(ex.Message);
                continue;
            }

            if (product is null)
            {
                Error("Stock columns: no product with this SKU (import the catalog first).");
                continue;
            }

            if (product.Type != ProductType.Stock)
            {
                Error("Stock columns are only for stock items.");
                continue;
            }

            if (reorderText.Length > 0)
            {
                if (!TryNumber(reorderText, out var level) || level < 0)
                {
                    Error("reorder_level must be a number, 0 or more (in the base unit).");
                }
                else if (reorderProducts.Add(product.Id))
                {
                    reorder.Add((product.Id, level));
                }
            }

            if (qtyText.Length == 0 && costText.Length == 0)
            {
                continue;
            }

            if (!TryNumber(qtyText, out var qty) || qty <= 0)
            {
                Error("opening_qty must be a number more than 0 (in this row's unit).");
                continue;
            }

            if (!TryNumber(costText.Length == 0 ? "0" : costText, out var cost) || cost < 0)
            {
                Error("opening_cost must be the cost of one unit of this row, 0 or more.");
                continue;
            }

            var unitCode = Get("unit");
            if (!unitByCode.TryGetValue(unitCode, out var unit) || !product.HasUnit(unit.Id))
            {
                Error($"The product has no unit '{unitCode}'.");
                continue;
            }

            if (!openingProducts.Add(product.Id))
            {
                Error("Opening stock is on more than one row of this product; give it on one row only.");
                continue;
            }

            var balance = await stock.GetBalanceAsync(actor.BranchId, product.Id, ct);
            if (balance is not null && balance.MovementCount > 0)
            {
                skipped.Add(product.Sku);
                continue;
            }

            try
            {
                var q = new Quantity(qty);
                opening.Add(new StockDocumentLine(product.Id, unit.Id, q, new Quantity(qty * product.QuantityInBase(unit.Id).Value),
                    new Money(cost), StockLineDirection.In));
            }
            catch (DomainException ex)
            {
                Error(ex.Message);
            }
        }

        return new Plan(new StockCsvSummary(opening.Count, reorder.Count, skipped, errors), opening, reorder);
    }

    private static bool TryNumber(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message);
        }
    }

    private static void Rule(Action change) => Rule(() =>
    {
        change();
        return true;
    });
}
