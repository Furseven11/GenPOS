using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>Totals of completed (not voided) sales, and of returns, in a period. Amounts as stored (VAT-inclusive totals).</summary>
public sealed record SalesAggregate(
    int Sales,
    decimal Gross,
    decimal RegularDiscounts,
    decimal SpecialDiscounts,
    decimal VatExemptions,
    decimal Total,
    decimal Vat,
    decimal VatableSales,
    decimal VatExemptSales,
    decimal ZeroRatedSales,
    decimal Cost,
    int Returns,
    decimal ReturnTotal,
    decimal ReturnVat,
    decimal ReturnCost,
    int Voids,
    decimal VoidTotal);

/// <summary>Sales of one UTC hour (the caller turns hours into store-local days).</summary>
public sealed record HourAggregate(DateTimeOffset HourUtc, int Sales, decimal Total, decimal Vat, decimal Cost, decimal VatableSales, decimal VatExemptSales,
    decimal ZeroRatedSales, decimal RegularDiscounts, decimal SpecialDiscounts, decimal Gross);

/// <summary>A group of sale lines (product, category, cashier): quantities in base units, net amounts, VAT, cost; returns netted.</summary>
public sealed record GroupAggregate(string Key, string Name, string? Detail, decimal Quantity, decimal Net, decimal Vat, decimal Cost, int Sales);

public sealed record MethodAggregate(string Code, string Name, int Payments, decimal Amount);

public sealed record StockAggregate(Guid ProductId, string Sku, string Name, string? Category, string BaseUnit, decimal OnHand, decimal AverageCost,
    decimal Value, decimal ReorderLevel, DateTimeOffset? LastSoldAt);

/// <param name="Name">With its size, as printed on the receipt.</param>
public sealed record SizeAggregate(Guid ProductId, Guid UnitId, string Name, decimal Quantity, decimal Net, int Sales);

public sealed record MealAggregate(string MealName, string ItemName, decimal Quantity, decimal Net, int Sales);

public sealed record MovementAggregate(Guid ProductId, string Sku, string Name, string Type, string? Reason, decimal Quantity, decimal Cost, int Count);

public sealed record PurchaseAggregate(string Supplier, Guid? ProductId, string? Product, decimal Quantity, decimal Cost, int Deliveries);

public sealed record VoidRow(DateTimeOffset OccurredAt, string Number, string? SeriesNumber, string SaleNumber, string? SaleSeriesNumber, decimal Total,
    string Reason, string UserName);

public sealed record ReturnRow(DateTimeOffset OccurredAt, string Number, string? SeriesNumber, string SaleNumber, string? OriginalSeriesNumber, decimal Total,
    decimal Vat, string RefundMethod, string Reason, string UserName);

public sealed record JournalDocRow(DateTimeOffset OccurredAt, string DocumentType, string DocumentNumber, string? UserName);

/// <summary>
/// One completed food sale (order type not None) for the food reports (Sprint 08e Step 4). <paramref name="ServerUserId"/> is who
/// opened the order, or the cashier for a sale rung up straight at the till. <paramref name="Fast"/> marks a fast food order.
/// </summary>
public sealed record FoodSaleRow(Guid SaleId, DateTimeOffset OccurredAt, string OrderType, Guid? ChannelId, string? ChannelName, Guid ServerUserId,
    string ServerName, int GuestCount, decimal Total, decimal ServiceCharge, decimal Commission, bool Fast = false);

/// <summary>Read-only report queries over the store's local records (SQL over indexed columns).</summary>
public interface IReportQueries
{
    Task<SalesAggregate> SalesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HourAggregate>> SalesByHourAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <param name="area">Only what this business sold: the Carinderia till, fast orders, or its own items on the Sell till; null = all.</param>
    Task<IReadOnlyList<GroupAggregate>> SalesByProductAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default, AreaFilter? area = null);

    /// <param name="area">Only what this business sold: the Carinderia till, fast orders, or its own items on the Sell till; null = all.</param>
    Task<IReadOnlyList<GroupAggregate>> SalesByCategoryAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default, AreaFilter? area = null);

    Task<IReadOnlyList<GroupAggregate>> SalesByCashierAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>By the salesperson tagged on the items (Sprint 14); items without one are left out. Returned items are taken off.</summary>
    Task<IReadOnlyList<GroupAggregate>> SalesBySalespersonAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Money received per payment method on completed sales (tendered minus change).</summary>
    Task<IReadOnlyList<MethodAggregate>> SalesByMethodAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Stock items of the store with balance and, when asked (it reads all sale lines), the last time each was sold.</summary>
    Task<IReadOnlyList<StockAggregate>> StockAsync(Guid tenantId, Guid branchId, bool withLastSold, CancellationToken cancellationToken = default,
        AreaFilter? area = null);

    Task<IReadOnlyList<MovementAggregate>> MovementsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default, AreaFilter? area = null);

    /// <summary>Posted deliveries (reversals netted) by supplier and product.</summary>
    Task<IReadOnlyList<PurchaseAggregate>> PurchasesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, bool byProduct,
        CancellationToken cancellationToken = default, AreaFilter? area = null);

    Task<IReadOnlyList<VoidRow>> VoidsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReturnRow>> ReturnsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Completed food sales in a period, one row each (Sprint 08e Step 4).</summary>
    Task<IReadOnlyList<FoodSaleRow>> FoodSalesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Fast order items by size (docs/SPRINT-12.md §4): completed sales, meal parts and extras included.</summary>
    Task<IReadOnlyList<SizeAggregate>> FastSizesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Meals sold by the item they were made with; the amount is the item with its parts and extras.</summary>
    Task<IReadOnlyList<MealAggregate>> FastMealsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>E-journal entries of a document type on a terminal (e.g. REPRINT).</summary>
    Task<IReadOnlyList<JournalDocRow>> JournalDocumentsAsync(Guid deviceId, string documentType, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>What the Inventory value report is made of (docs/SPRINT-52.md): stock now, the changes from <paramref name="fromUtc"/> on, and what was counted.</summary>
    Task<InventoryFacts> InventoryAsync(Guid tenantId, Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default,
        AreaFilter? area = null);

    /// <summary>Every stock change of these products before <paramref name="toUtc"/>, oldest first.</summary>
    Task<IReadOnlyList<InventoryCostStep>> InventoryCostsAsync(Guid branchId, IReadOnlyCollection<Guid> products, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
}

public sealed record InventoryFacts(IReadOnlyList<InventoryItem> Items, IReadOnlyList<InventoryBalance> Balances, IReadOnlyList<InventoryFlow> Flows,
    IReadOnlySet<Guid> Counted);
