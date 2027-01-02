using System.Globalization;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Purchasing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Suppliers, supplier ledger, purchase orders, expenses and report queries of the fake store (Sprint 08).</summary>
internal sealed partial class FakeStore : ISupplierRepository, ISupplierLedgerRepository, IPurchaseOrderRepository, IExpenseRepository,
    IExpenseSettingsRepository, IReportQueries
{
    private readonly List<Supplier> _pendingSuppliers = [];
    private readonly List<SupplierAccount> _pendingSupplierAccounts = [];
    private readonly List<SupplierTransaction> _pendingSupplierTransactions = [];
    private readonly List<PurchaseOrder> _pendingOrders = [];
    private readonly List<Expense> _pendingExpenses = [];

    public List<Supplier> Suppliers { get; } = [];
    public List<SupplierAccount> SupplierAccounts { get; } = [];
    public List<SupplierTransaction> SupplierTransactions { get; } = [];
    public List<PurchaseOrder> PurchaseOrders { get; } = [];
    public List<Expense> Expenses { get; } = [];
    public ExpenseSettings ExpenseSettingsValue { get; set; } = ExpenseSettings.Default;

    partial void ClearPurchasingPending()
    {
        _pendingSuppliers.Clear();
        _pendingSupplierAccounts.Clear();
        _pendingSupplierTransactions.Clear();
        _pendingOrders.Clear();
        _pendingExpenses.Clear();
    }

    private IEnumerable<Supplier> AllSuppliers => Suppliers.Concat(_pendingSuppliers);
    private IEnumerable<SupplierTransaction> AllSupplierTransactions => SupplierTransactions.Concat(_pendingSupplierTransactions);

    Task<Supplier?> ISupplierRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(AllSuppliers.FirstOrDefault(s => s.Id == id));

    Task<Supplier?> ISupplierRepository.GetByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken) =>
        Task.FromResult(AllSuppliers.FirstOrDefault(s => s.TenantId == tenantId && string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase)));

    Task<IReadOnlyList<Supplier>> ISupplierRepository.SearchAsync(Guid tenantId, string? text, int take, bool includeInactive,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Supplier>>(AllSuppliers
            .Where(s => s.TenantId == tenantId && (includeInactive || s.Status == SupplierStatus.Active))
            .Where(s => string.IsNullOrWhiteSpace(text) || s.Name.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)
                        || s.Code.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Take(take).ToList());

    Task<IReadOnlyList<Supplier>> ISupplierRepository.ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Supplier>>(AllSuppliers.Where(s => ids.Contains(s.Id)).ToList());

    Task<string> ISupplierRepository.NextCodeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var max = AllSuppliers.Where(s => s.TenantId == tenantId && s.Code.Length > 1 && s.Code[0] == 'S')
            .Select(s => int.TryParse(s.Code[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        return Task.FromResult($"S{max + 1:0000}");
    }

    public void Add(Supplier supplier)
    {
        _pendingSuppliers.Add(supplier);
        Stage(() => Suppliers.Add(supplier));
    }

    Task<SupplierAccount?> ISupplierLedgerRepository.GetAccountAsync(Guid branchId, Guid supplierId, CancellationToken cancellationToken) =>
        Task.FromResult(SupplierAccounts.Concat(_pendingSupplierAccounts).FirstOrDefault(a => a.BranchId == branchId && a.SupplierId == supplierId));

    Task<IReadOnlyList<SupplierAccount>> ISupplierLedgerRepository.ListAccountsAsync(Guid branchId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierAccount>>(SupplierAccounts.Where(a => a.BranchId == branchId).ToList());

    Task<IReadOnlyList<SupplierTransaction>> ISupplierLedgerRepository.ListTransactionsAsync(Guid branchId, Guid supplierId,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierTransaction>>(AllSupplierTransactions.Where(t => t.BranchId == branchId && t.SupplierId == supplierId)
            .OrderBy(t => t.OccurredAt).ToList());

    Task<IReadOnlyList<SupplierTransaction>> ISupplierLedgerRepository.ListTransactionsForSuppliersAsync(Guid branchId,
        IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierTransaction>>(AllSupplierTransactions
            .Where(t => t.BranchId == branchId && supplierIds.Contains(t.SupplierId)).OrderBy(t => t.OccurredAt).ToList());

    Task<SupplierTransaction?> ISupplierLedgerRepository.GetTransactionAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(AllSupplierTransactions.FirstOrDefault(t => t.Id == id));

    Task<IReadOnlyList<SupplierTransaction>> ISupplierLedgerRepository.ListByReferenceAsync(Guid referenceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierTransaction>>(AllSupplierTransactions.Where(t => t.ReferenceId == referenceId).OrderBy(t => t.OccurredAt)
            .ToList());

    Task<IReadOnlyList<SupplierTransaction>> ISupplierLedgerRepository.ListReversalsAsync(Guid transactionId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierTransaction>>(AllSupplierTransactions.Where(t => t.ReversalOfId == transactionId).ToList());

    public void Add(SupplierAccount account)
    {
        _pendingSupplierAccounts.Add(account);
        Stage(() => SupplierAccounts.Add(account));
    }

    public void Add(SupplierTransaction transaction)
    {
        _pendingSupplierTransactions.Add(transaction);
        Stage(() => SupplierTransactions.Add(transaction));
    }

    Task<PurchaseOrder?> IPurchaseOrderRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(PurchaseOrders.Concat(_pendingOrders).FirstOrDefault(o => o.Id == id));

    Task<IReadOnlyList<PurchaseOrder>> IPurchaseOrderRepository.ListAsync(Guid branchId, bool openOnly, int take, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PurchaseOrder>>(PurchaseOrders.Where(o => o.BranchId == branchId && (!openOnly || o.IsOpen))
            .OrderByDescending(o => o.Number, StringComparer.Ordinal).Take(take).ToList());

    public void Add(PurchaseOrder order)
    {
        _pendingOrders.Add(order);
        Stage(() => PurchaseOrders.Add(order));
    }

    Task<Expense?> IExpenseRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Expenses.Concat(_pendingExpenses).FirstOrDefault(e => e.Id == id));

    Task<IReadOnlyList<Expense>> IExpenseRepository.ListAsync(Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Expense>>(Expenses.Where(e => e.BranchId == branchId && e.SpentOn >= from && e.SpentOn <= to)
            .OrderByDescending(e => e.OccurredAt).ToList());

    Task<IReadOnlySet<Guid>> IExpenseRepository.ListLinkedMovementsAsync(IReadOnlyCollection<Guid> cashMovementIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(Expenses.Concat(_pendingExpenses).Where(e => e.CashMovementId is { } id && cashMovementIds.Contains(id))
            .Select(e => e.CashMovementId!.Value).ToHashSet());

    public void Add(Expense expense)
    {
        _pendingExpenses.Add(expense);
        Stage(() => Expenses.Add(expense));
    }

    Task<ExpenseSettings> IExpenseSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(ExpenseSettingsValue);

    Task IExpenseSettingsRepository.SaveAsync(Guid tenantId, ExpenseSettings settings, Guid? changedBy, CancellationToken cancellationToken)
    {
        Stage(() => ExpenseSettingsValue = settings);
        return Task.CompletedTask;
    }

    // Report queries over the fake's sales (enough for the handler's rules; the SQL is tested in Infrastructure.Tests).
    private IEnumerable<Sale> Completed(Guid branchId, DateTimeOffset f, DateTimeOffset t) =>
        Sales.Where(s => s.BranchId == branchId && s.Status == SaleStatus.Completed && s.OccurredAt >= f && s.OccurredAt < t);

    private IEnumerable<SaleReturn> ReturnsIn(Guid branchId, DateTimeOffset f, DateTimeOffset t) =>
        SaleReturns.Where(r => r.BranchId == branchId && r.OccurredAt >= f && r.OccurredAt < t);

    Task<SalesAggregate> IReportQueries.SalesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        var s = Completed(branchId, fromUtc, toUtc).ToList();
        var r = ReturnsIn(branchId, fromUtc, toUtc).ToList();
        var v = Sales.Where(x => x.BranchId == branchId && x.Status == SaleStatus.Voided && x.OccurredAt >= fromUtc && x.OccurredAt < toUtc).ToList();
        return Task.FromResult(new SalesAggregate(s.Count, s.Sum(x => x.GrossTotal.Amount), s.Sum(x => x.LineDiscounts.Amount + x.SaleDiscount.Amount),
            s.Sum(x => x.SpecialDiscounts.Amount), s.Sum(x => x.VatExemptions.Amount), s.Sum(x => x.Total.Amount), s.Sum(x => x.VatAmount.Amount),
            s.Sum(x => x.VatableSales.Amount), s.Sum(x => x.VatExemptSales.Amount), s.Sum(x => x.ZeroRatedSales.Amount), s.Sum(x => x.CostTotal.Amount),
            r.Count, r.Sum(x => x.Total.Amount), r.Sum(x => x.VatAmount.Amount), r.Sum(x => x.Lines.Sum(l => l.CostAmount.Amount)),
            v.Count, v.Sum(x => x.Total.Amount)));
    }

    Task<IReadOnlyList<FoodSaleRow>> IReportQueries.FoodSalesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FoodSaleRow>>(Completed(branchId, fromUtc, toUtc)
            .Where(s => s.OrderType != OrderType.None)
            .OrderBy(s => s.OccurredAt)
            .Select(s => new FoodSaleRow(s.Id, s.OccurredAt, s.OrderType.ToString(), s.ChannelId, s.ChannelName, s.ServerUserId ?? s.UserId,
                Users.FirstOrDefault(u => u.Id == (s.ServerUserId ?? s.UserId))?.DisplayName ?? "Unknown", s.GuestCount, s.Total.Amount,
                s.ServiceChargeTotal.Amount, s.ChannelCommission.Amount, s.OrderCode is not null))
            .ToList());

    Task<IReadOnlyList<SizeAggregate>> IReportQueries.FastSizesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SizeAggregate>>([]); // covered on the real database (FastFoodPersistenceTests)

    Task<IReadOnlyList<MealAggregate>> IReportQueries.FastMealsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MealAggregate>>([]);

    Task<IReadOnlyList<HourAggregate>> IReportQueries.SalesByHourAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HourAggregate>>(Completed(branchId, fromUtc, toUtc)
            .GroupBy(s => new DateTimeOffset(s.OccurredAt.UtcDateTime.Year, s.OccurredAt.UtcDateTime.Month, s.OccurredAt.UtcDateTime.Day,
                s.OccurredAt.UtcDateTime.Hour, 0, 0, TimeSpan.Zero))
            .Select(g => new HourAggregate(g.Key, g.Count(), g.Sum(x => x.Total.Amount), g.Sum(x => x.VatAmount.Amount), g.Sum(x => x.CostTotal.Amount),
                g.Sum(x => x.VatableSales.Amount), g.Sum(x => x.VatExemptSales.Amount), g.Sum(x => x.ZeroRatedSales.Amount),
                g.Sum(x => x.LineDiscounts.Amount + x.SaleDiscount.Amount), g.Sum(x => x.SpecialDiscounts.Amount), g.Sum(x => x.GrossTotal.Amount)))
            .ToList());

    Task<IReadOnlyList<GroupAggregate>> IReportQueries.SalesByProductAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken, Domain.Catalog.AreaFilter? area) =>
        Task.FromResult<IReadOnlyList<GroupAggregate>>(Completed(branchId, fromUtc, toUtc)
            .SelectMany(s => s.Lines.Select(l => (Sale: s, Line: l)))
            .GroupBy(x => x.Line.ProductId)
            .Select(g => new GroupAggregate(g.Key.ToString(), g.First().Line.Name, g.First().Line.Sku, g.Sum(x => x.Line.QuantityInBase.Value),
                g.Sum(x => x.Line.Net.Amount), g.Sum(x => x.Line.VatAmount.Amount), g.Sum(x => x.Line.CostAmount.Amount),
                g.Select(x => x.Sale.Id).Distinct().Count()))
            .ToList());

    Task<IReadOnlyList<GroupAggregate>> IReportQueries.SalesByCategoryAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken, Domain.Catalog.AreaFilter? area) => Task.FromResult<IReadOnlyList<GroupAggregate>>([]);

    Task<IReadOnlyList<GroupAggregate>> IReportQueries.SalesByCashierAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GroupAggregate>>([]);

    Task<IReadOnlyList<MethodAggregate>> IReportQueries.SalesByMethodAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MethodAggregate>>(Completed(branchId, fromUtc, toUtc).SelectMany(s => s.Payments)
            .GroupBy(p => p.MethodCode).Select(g => new MethodAggregate(g.Key, g.First().MethodName, g.Count(), g.Sum(p => p.Amount.Amount))).ToList());

    // Tested on a real database: InventoryValuePersistenceTests.
    Task<InventoryFacts> IReportQueries.InventoryAsync(Guid tenantId, Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken,
        Domain.Catalog.AreaFilter? area) => Task.FromResult(new InventoryFacts([], [], [], new HashSet<Guid>()));

    Task<IReadOnlyList<Application.Reports.InventoryCostStep>> IReportQueries.InventoryCostsAsync(Guid branchId, IReadOnlyCollection<Guid> products, DateTimeOffset toUtc,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Application.Reports.InventoryCostStep>>([]);

    Task<IReadOnlyList<StockAggregate>> IReportQueries.StockAsync(Guid tenantId, Guid branchId, bool withLastSold, CancellationToken cancellationToken, Domain.Catalog.AreaFilter? area) =>
        Task.FromResult<IReadOnlyList<StockAggregate>>(Balances.Where(b => b.BranchId == branchId)
            .Select(b => new StockAggregate(b.ProductId, string.Empty, string.Empty, null, "PC", b.OnHand.Value, b.AverageCost.Amount,
                decimal.Round(b.OnHand.Value * b.AverageCost.Amount, 2), b.ReorderLevel.Value, null)).ToList());

    Task<IReadOnlyList<MovementAggregate>> IReportQueries.MovementsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken, Domain.Catalog.AreaFilter? area) => Task.FromResult<IReadOnlyList<MovementAggregate>>([]);

    Task<IReadOnlyList<PurchaseAggregate>> IReportQueries.PurchasesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, bool byProduct,
        CancellationToken cancellationToken, Domain.Catalog.AreaFilter? area) => Task.FromResult<IReadOnlyList<PurchaseAggregate>>([]);

    Task<IReadOnlyList<VoidRow>> IReportQueries.VoidsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<VoidRow>>([]);

    Task<IReadOnlyList<ReturnRow>> IReportQueries.ReturnsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ReturnRow>>([]);

    Task<IReadOnlyList<JournalDocRow>> IReportQueries.JournalDocumentsAsync(Guid deviceId, string documentType, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<JournalDocRow>>([]);

    // Cash additions for Sprint 08.
    Task<CashMovement?> ICashRepository.GetMovementAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(CashMovements.Concat(_pendingMovements).FirstOrDefault(m => m.Id == id));

    Task<IReadOnlyList<CashMovement>> ICashRepository.ListExpenseOutsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CashMovement>>(CashMovements.Where(m => m.BranchId == branchId && m.Kind == CashMovementKind.CashOut
                && m.Reason == CashReason.Expense && m.OccurredAt >= fromUtc && m.OccurredAt < toUtc)
            .OrderBy(m => m.OccurredAt).ToList());
}
