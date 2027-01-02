using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Sales;

/// <summary>Product set-up for selling: quantity price breaks (prices.manage) and the product photo (catalog.manage).</summary>
public sealed class ProductSalesSetupHandler(
    IAuthorizationService authorization,
    IProductRepository products,
    IUnitRepository units,
    IPriceListRepository priceLists,
    IPriceBreakRepository priceBreaks,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const int MaxBreaksPerUnit = PriceBreaks.MaxPerUnit;

    /// <summary>Breaks in force now for each unit of the product (default price list).</summary>
    public async Task<IReadOnlyList<UnitPriceBreaks>> GetPriceBreaksAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var product = await LoadAsync(actor, productId, cancellationToken);
        var defaultList = (await priceLists.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(l => l.IsDefault);
        var unitMap = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id);
        var rows = defaultList is null ? [] : (await priceBreaks.ListForProductsAsync([product.Id], cancellationToken))
            .Where(b => b.PriceListId == defaultList.Id).ToList();
        var now = clock.UtcNow;
        return product.Units.OrderBy(u => u.QuantityInBase)
            .Select(u => new UnitPriceBreaks(u.UnitId, unitMap.GetValueOrDefault(u.UnitId)?.Code ?? "?",
                PriceBreaks.InForce(rows.Where(r => r.UnitId == u.UnitId), now)
                    .Select(b => new PriceBreakInput(b.MinQuantity.Value, (b.BundleTotal ?? b.Price).Amount, b.IsBundle)).ToList()))
            .ToList();
    }

    /// <summary>Replaces the unit's breaks from now on (append-only rows: new or changed breaks, and removals as empty rows).</summary>
    public async Task SetPriceBreaksAsync(SetPriceBreaksCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.PricesManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        if (!product.HasUnit(command.UnitId))
        {
            throw new ValidationException("This unit is not set up for the product.");
        }

        var unit = (await units.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(u => u.Id == command.UnitId)
                   ?? throw new ValidationException("Unit not found.");
        var ordered = Rule(() => PriceBreaks.Checked(command.Breaks.Where(b => b.MinQuantity != 0 || b.Price != 0).Select(b => new TypedBreak(b.MinQuantity, b.Price, b.Bundle)),
            unit.Code, unit.DecimalPlaces));

        var defaultList = (await priceLists.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(l => l.IsDefault)
                          ?? throw new ValidationException("Set the retail price first.");
        var now = clock.UtcNow;
        var current = PriceBreaks.InForce((await priceBreaks.ListForProductsAsync([product.Id], cancellationToken))
            .Where(b => b.PriceListId == defaultList.Id && b.UnitId == command.UnitId), now);

        var rows = PriceBreaks.Changes(current, ordered)
            .Select(c => new PriceBreak(ids.NewId(), actor.TenantId, defaultList.Id, product.Id, command.UnitId, c.MinQuantity, c.Price, now, now, actor.UserId, c.BundleTotal))
            .ToList();
        if (rows.Count == 0)
        {
            return;
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            rows.ForEach(priceBreaks.Add);
            await outbox.EnqueueAsync(SalesEvents.PriceBreaksSet, "product", product.Id, new
            {
                ProductId = product.Id,
                product.TenantId,
                PriceListId = defaultList.Id,
                command.UnitId,
                Rows = rows.Select(r => new
                {
                    r.Id,
                    MinQuantity = r.MinQuantity.Value,
                    Price = r.Price?.Amount,
                    BundleTotal = r.BundleTotal?.Amount,
                    r.EffectiveFrom,
                    r.CreatedAt,
                    r.CreatedBy,
                }),
            }, ct);
            await auditLog.AppendAsync(Audit(actor, "price_breaks.set", "product", product.Id,
                new { product.Sku, unit = unit.Code, breaks = ordered.Select(b => new { MinQuantity = b.MinQuantity.Value, Price = b.Price.Amount, BundleTotal = b.BundleTotal?.Amount }) },
                new { breaks = current.Select(c => new { MinQuantity = c.MinQuantity.Value, Price = c.Price.Amount, BundleTotal = c.BundleTotal?.Amount }) }), ct);
        }, cancellationToken);
    }

    /// <summary>Records the photo file the app saved in its data folder (or clears it with null).</summary>
    public async Task SetImageAsync(SetProductImageCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        var old = product.ImageFile;
        Rule(() => product.SetImage(command.FileName, clock.UtcNow));
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(CatalogEvents.ProductUpdated, "product", product.Id, CatalogPayloads.Product(product), ct);
            await auditLog.AppendAsync(Audit(actor, "product.photo_set", "product", product.Id, new { product.Sku, photo = product.ImageFile },
                new { photo = old }), ct);
        }, cancellationToken);
    }

    private async Task<Domain.Catalog.Product> LoadAsync(Actor actor, Guid productId, CancellationToken ct)
    {
        var product = await products.GetAsync(productId, ct);
        if (product is null || product.TenantId != actor.TenantId)
        {
            throw new ValidationException("Product not found.");
        }

        return product;
    }
}
