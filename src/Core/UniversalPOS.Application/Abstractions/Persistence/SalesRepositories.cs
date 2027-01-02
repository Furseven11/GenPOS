using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <param name="UserId">Only this cashier's sales when set.</param>
public sealed record SaleListQuery(Guid BranchId, DateTimeOffset FromUtc, DateTimeOffset ToUtc, Guid? UserId, int Take);

public interface ISaleRepository
{
    /// <summary>The sale with its lines and payments (tracked, so a void can mark it).</summary>
    Task<Sale?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Newest first, with payments (lines are loaded too; a day's list is small).</summary>
    Task<IReadOnlyList<Sale>> ListAsync(SaleListQuery query, CancellationToken cancellationToken = default);

    Task<SaleVoid?> GetVoidAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Voids by their own ids.</summary>
    Task<IReadOnlyList<SaleVoid>> ListVoidsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>Returns by their own ids, with lines.</summary>
    Task<IReadOnlyList<SaleReturn>> ListReturnsByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Sale>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    void Add(Sale sale);

    void Add(SaleVoid saleVoid);

    void Add(SaleReturn saleReturn);

    Task<SaleReturn?> GetReturnAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Returns against a sale, oldest first, with lines.</summary>
    Task<IReadOnlyList<SaleReturn>> ListReturnsAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Returns made at the branch in a period, newest first.</summary>
    Task<IReadOnlyList<SaleReturn>> ListReturnsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Completed sales with a special discount in a period (with lines), oldest first; one type when given.</summary>
    Task<IReadOnlyList<Sale>> ListSpecialAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string? typeCode,
        CancellationToken cancellationToken = default);

    /// <summary>Gross of BNPC-discounted lines on completed sales to these beneficiaries in a period (weekly cap).</summary>
    Task<decimal> BnpcPurchasesAsync(IReadOnlyCollection<Guid> beneficiaryIds, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
}

public interface IHeldCartRepository
{
    /// <summary>Held carts of this device, oldest first.</summary>
    Task<IReadOnlyList<HeldCart>> ListAsync(Guid deviceId, CancellationToken cancellationToken = default);

    Task<HeldCart?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    void Add(HeldCart cart);

    /// <summary>Held carts are drafts that never leave the device; resuming deletes them.</summary>
    void Remove(HeldCart cart);
}

public interface IPriceBreakRepository
{
    Task<IReadOnlyList<PriceBreak>> ListForProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);

    /// <summary>The row to change; only for <see cref="PriceBreak.TakeBundleTotal"/>.</summary>
    Task<PriceBreak?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    void Add(PriceBreak priceBreak);
}

/// <summary>Sales settings as versioned rows of <c>business_settings</c> (key "sales").</summary>
public interface ISalesSettingsRepository
{
    Task<SalesSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, SalesSettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}
