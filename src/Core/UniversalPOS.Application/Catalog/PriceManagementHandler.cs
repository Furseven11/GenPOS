using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Catalog;

/// <param name="Amount">VAT-inclusive price (per the business tax settings). Null on the store list = back to the default price.</param>
/// <param name="EffectiveFrom">UTC start; null = now. Up to 366 days ahead.</param>
/// <param name="StoreList">True to set this store's own price instead of the business-wide default.</param>
public sealed record SetPriceCommand(
    Guid ProductId,
    Guid UnitId,
    decimal? Amount,
    DateTimeOffset? EffectiveFrom = null,
    bool StoreList = false,
    Guid? ApprovalId = null);

public sealed record TaxSettingsItem(bool VatRegistered, bool PricesIncludeVat);

/// <summary>Prices are append-only rows with an effective date (prices.manage). History and future changes are kept.</summary>
public sealed class PriceManagementHandler(
    IAuthorizationService authorization,
    IProductRepository products,
    IBranchRepository branches,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    ITaxSettingsRepository taxSettings,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    /// <summary>How far in the past a start time may be (clock drift, slow form). Older history is never rewritten.</summary>
    public static readonly TimeSpan BackdateTolerance = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan MaxScheduleAhead = TimeSpan.FromDays(366);

    public async Task<Guid> SetPriceAsync(SetPriceCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.PricesManage, command.ApprovalId, cancellationToken);
        var product = await products.GetAsync(command.ProductId, cancellationToken);
        if (product is null || product.TenantId != actor.TenantId)
        {
            throw new ValidationException("Product not found.");
        }

        if (!product.HasUnit(command.UnitId))
        {
            throw new ValidationException("This unit is not set up for the product.");
        }

        if (command.Amount is null && !command.StoreList)
        {
            throw new ValidationException("Enter a price.");
        }

        var now = clock.UtcNow;
        var from = command.EffectiveFrom?.ToUniversalTime() ?? now;
        if (from < now - BackdateTolerance)
        {
            throw new ValidationException("A price can't start in the past.");
        }

        if (from > now + MaxScheduleAhead)
        {
            throw new ValidationException("A price can be scheduled at most one year ahead.");
        }

        if (from < now)
        {
            from = now;
        }

        var (list, isNewList) = await ListForAsync(actor, command.StoreList, now, cancellationToken);
        var price = Rule(() => new ProductPrice(ids.NewId(), actor.TenantId, list.Id, product.Id, command.UnitId,
            command.Amount is { } a ? new Money(a) : null, from, now, actor.UserId));
        var unitPrices = (await prices.ListForProductsAsync([product.Id], cancellationToken)).Where(p => p.UnitId == command.UnitId);
        var previous = PriceResolver.InForce(unitPrices, list.Id, from);

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (isNewList)
            {
                priceLists.Add(list);
                await outbox.EnqueueAsync(CatalogEvents.PriceListCreated, "price_list", list.Id,
                    new { list.Id, list.TenantId, list.Code, list.Name, list.BranchId }, ct);
            }

            prices.Add(price);
            await outbox.EnqueueAsync(CatalogEvents.PriceSet, "product_price", price.Id, CatalogPayloads.Price(price), ct);
            await auditLog.AppendAsync(Audit(actor, "price.set", "product", product.Id,
                new { product.Sku, command.UnitId, Amount = command.Amount, EffectiveFrom = from, List = list.Code },
                previous is null ? null : new { Amount = previous.Amount?.Amount, previous.EffectiveFrom }), ct);
        }, cancellationToken);
        return price.Id;
    }

    public async Task<TaxSettingsItem> GetTaxSettingsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var settings = await taxSettings.GetAsync(actor.TenantId, cancellationToken);
        return new TaxSettingsItem(settings.VatRegistered, settings.PricesIncludeVat);
    }

    /// <summary>The default list, or this store's own list (created on first use with an id every device of the store shares).</summary>
    internal async Task<(PriceList List, bool IsNew)> ListForAsync(Actor actor, bool storeList, DateTimeOffset now, CancellationToken ct)
    {
        var lists = await priceLists.ListAsync(actor.TenantId, ct);
        if (!storeList)
        {
            var defaultList = lists.FirstOrDefault(l => l.IsDefault);
            return defaultList is not null
                ? (defaultList, false)
                : (new PriceList(SeedIds.For(actor.TenantId, "price-list:default"), actor.TenantId, PriceList.DefaultCode, "Default prices",
                    null, now), true);
        }

        if (lists.FirstOrDefault(l => l.BranchId == actor.BranchId) is { } existing)
        {
            return (existing, false);
        }

        var branch = await branches.GetAsync(actor.BranchId, ct) ?? throw new ValidationException("Branch not found.");
        var code = "S-" + actor.BranchId.ToString("N")[..8].ToUpperInvariant();
        var name = $"{branch.Name} prices";
        return (new PriceList(SeedIds.For(actor.TenantId, "price-list:branch:" + actor.BranchId.ToString("N")), actor.TenantId, code,
            name.Length <= 100 ? name : name[..100], actor.BranchId, now, actor.UserId), true);
    }
}
