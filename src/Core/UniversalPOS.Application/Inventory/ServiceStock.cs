using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Inventory;

/// <summary>Every service of a branch keeps its own stock (docs/SPRINT-39.md): reads and opens the balance of the right one.</summary>
internal static class ServiceStock
{
    /// <param name="places">Per product the service whose stock is wanted (<see cref="ServiceRules.Place"/>).</param>
    public static async Task<Dictionary<Guid, StockBalance>> ListAtAsync(this IStockRepository stock, Guid branchId, IReadOnlyDictionary<Guid, BusinessArea> places,
        CancellationToken ct) =>
        (await stock.ListBalancesAsync(branchId, places.Keys.ToList(), ct)).Where(b => places.GetValueOrDefault(b.ProductId) == b.Area)
            .ToDictionary(b => b.ProductId);

    /// <summary>The service whose stock goods go into; a service that did not use the product before uses it from now on. Inside a unit of work.</summary>
    public static async Task<BusinessArea> ReceivesAsync(this IProductRepository products, IOutboxWriter outbox, IAuditLog auditLog, Actor actor, Guid productId,
        BusinessArea? service, BusinessArea active, DateTimeOffset now, CancellationToken ct)
    {
        var product = await products.GetAsync(productId, ct) ?? throw new ValidationException("Product not found.");
        var place = ServiceRules.Receives(service, product.Areas, active);
        if ((product.Areas & place) == 0)
        {
            var before = product.Areas;
            product.SetAreas(before | place, now);
            await outbox.EnqueueAsync(CatalogEvents.ProductUpdated, "product", product.Id, CatalogPayloads.Product(product), ct);
            await auditLog.AppendAsync(new AuditEntry("product.areas_updated", "product", product.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, AuditJson.Of(new { Areas = before.ToString() }), AuditJson.Of(new { Areas = product.Areas.ToString() })), ct);
        }

        return place;
    }

    /// <summary>What one base unit costs in the service, or elsewhere in the branch when the service has no cost yet.</summary>
    public static async Task<Money> CostAsync(this IStockRepository stock, StockBalance here, CancellationToken ct) =>
        here.AverageCost > Money.Zero ? here.AverageCost
            : (await stock.ListBalancesAsync(here.BranchId, [here.ProductId], ct)).OrderBy(b => b.Area).Select(b => b.AverageCost)
                .FirstOrDefault(c => c > Money.Zero);

    /// <summary>The balance to change, made when the service never had this product. Inside a unit of work.</summary>
    public static async Task<StockBalance> OpenAsync(this IStockRepository stock, IIdGenerator ids, Actor actor, Guid productId, BusinessArea place,
        DateTimeOffset now, CancellationToken ct)
    {
        var balance = await stock.GetBalanceAsync(actor.BranchId, productId, place, ct);
        if (balance is null)
        {
            balance = new StockBalance(ids.NewId(), actor.TenantId, actor.BranchId, productId, place, now);
            stock.Add(balance);
        }

        return balance;
    }
}
