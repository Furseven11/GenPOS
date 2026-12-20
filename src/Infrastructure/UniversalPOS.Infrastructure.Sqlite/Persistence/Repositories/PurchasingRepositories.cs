using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Purchasing;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class SupplierRepository(LocalDbContext db) : ISupplierRepository
{
    public async Task<Supplier?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Suppliers.Local.FirstOrDefault(s => s.Id == id) ?? await db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    public async Task<Supplier?> GetByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        var upper = code.Trim().ToUpperInvariant();
        return db.Suppliers.Local.FirstOrDefault(s => s.TenantId == tenantId && s.Code == upper)
               ?? await db.Suppliers.FirstOrDefaultAsync(s => s.TenantId == tenantId && s.Code == upper, cancellationToken);
    }

    public async Task<IReadOnlyList<Supplier>> SearchAsync(Guid tenantId, string? text, int take, bool includeInactive,
        CancellationToken cancellationToken = default)
    {
        var q = db.Suppliers.AsNoTracking().Where(s => s.TenantId == tenantId);
        if (!includeInactive)
        {
            q = q.Where(s => s.Status != SupplierStatus.Inactive);
        }

        foreach (var word in (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = "%" + word.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal) + "%";
            q = q.Where(s => EF.Functions.Like(s.Name, pattern, "\\") || EF.Functions.Like(s.Code, pattern, "\\")
                             || (s.ContactPerson != null && EF.Functions.Like(s.ContactPerson, pattern, "\\"))
                             || (s.Phone != null && EF.Functions.Like(s.Phone, pattern, "\\")));
        }

        return await q.OrderBy(s => s.Name).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Supplier>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new List<Supplier>();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            result.AddRange(await db.Suppliers.AsNoTracking().Where(s => chunk.Contains(s.Id)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public async Task<string> NextCodeAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var codes = await db.Suppliers.AsNoTracking().Where(s => s.TenantId == tenantId && s.Code.StartsWith("S")).Select(s => s.Code)
            .ToListAsync(cancellationToken);
        codes.AddRange(db.Suppliers.Local.Where(s => s.TenantId == tenantId).Select(s => s.Code));
        var max = codes.Where(c => c.Length > 1 && c[0] == 'S')
            .Select(c => int.TryParse(c.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        return string.Create(CultureInfo.InvariantCulture, $"S{max + 1:0000}");
    }

    public void Add(Supplier supplier) => db.Suppliers.Add(supplier);
}

internal sealed class SupplierLedgerRepository(LocalDbContext db) : ISupplierLedgerRepository
{
    public async Task<SupplierAccount?> GetAccountAsync(Guid branchId, Guid supplierId, CancellationToken cancellationToken = default) =>
        db.SupplierAccounts.Local.FirstOrDefault(a => a.BranchId == branchId && a.SupplierId == supplierId)
        ?? await db.SupplierAccounts.FirstOrDefaultAsync(a => a.BranchId == branchId && a.SupplierId == supplierId, cancellationToken);

    public async Task<IReadOnlyList<SupplierAccount>> ListAccountsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        await db.SupplierAccounts.AsNoTracking().Where(a => a.BranchId == branchId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SupplierTransaction>> ListTransactionsAsync(Guid branchId, Guid supplierId, CancellationToken cancellationToken = default)
    {
        var saved = await db.SupplierTransactions.AsNoTracking().Where(t => t.BranchId == branchId && t.SupplierId == supplierId)
            .ToListAsync(cancellationToken);
        return WithStaged(saved, t => t.BranchId == branchId && t.SupplierId == supplierId);
    }

    public async Task<IReadOnlyList<SupplierTransaction>> ListTransactionsForSuppliersAsync(Guid branchId, IReadOnlyCollection<Guid> supplierIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(supplierIds);
        var result = new List<SupplierTransaction>();
        foreach (var chunk in supplierIds.Distinct().Chunk(500))
        {
            result.AddRange(await db.SupplierTransactions.AsNoTracking().Where(t => t.BranchId == branchId && chunk.Contains(t.SupplierId))
                .ToListAsync(cancellationToken));
        }

        return WithStaged(result, t => t.BranchId == branchId && supplierIds.Contains(t.SupplierId));
    }

    public async Task<SupplierTransaction?> GetTransactionAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.SupplierTransactions.Local.FirstOrDefault(t => t.Id == id)
        ?? await db.SupplierTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SupplierTransaction>> ListByReferenceAsync(Guid referenceId, CancellationToken cancellationToken = default)
    {
        var saved = await db.SupplierTransactions.AsNoTracking().Where(t => t.ReferenceId == referenceId).ToListAsync(cancellationToken);
        return WithStaged(saved, t => t.ReferenceId == referenceId);
    }

    public async Task<IReadOnlyList<SupplierTransaction>> ListReversalsAsync(Guid transactionId, CancellationToken cancellationToken = default)
    {
        var saved = await db.SupplierTransactions.AsNoTracking().Where(t => t.ReversalOfId == transactionId).ToListAsync(cancellationToken);
        return WithStaged(saved, t => t.ReversalOfId == transactionId);
    }

    public void Add(SupplierAccount account) => db.SupplierAccounts.Add(account);

    public void Add(SupplierTransaction transaction) => db.SupplierTransactions.Add(transaction);

    /// <summary>Saved lines plus lines staged in the current unit of work, oldest first.</summary>
    private List<SupplierTransaction> WithStaged(List<SupplierTransaction> saved, Func<SupplierTransaction, bool> match)
    {
        var ids = saved.Select(t => t.Id).ToHashSet();
        saved.AddRange(db.SupplierTransactions.Local.Where(t => match(t) && !ids.Contains(t.Id)));
        return saved.OrderBy(t => t.OccurredAt).ThenBy(t => t.Id).ToList();
    }
}

internal sealed class PurchaseOrderRepository(LocalDbContext db) : IPurchaseOrderRepository
{
    public async Task<PurchaseOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.PurchaseOrders.Local.FirstOrDefault(o => o.Id == id) ?? await db.PurchaseOrders.FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

    public async Task<IReadOnlyList<PurchaseOrder>> ListAsync(Guid branchId, bool openOnly, int take, CancellationToken cancellationToken = default)
    {
        var q = db.PurchaseOrders.AsNoTracking().Where(o => o.BranchId == branchId);
        if (openOnly)
        {
            q = q.Where(o => o.Status == PurchaseOrderStatus.Ordered || o.Status == PurchaseOrderStatus.PartlyReceived);
        }

        return await q.OrderByDescending(o => o.CreatedAt).Take(take).ToListAsync(cancellationToken);
    }

    public void Add(PurchaseOrder order) => db.PurchaseOrders.Add(order);
}

internal sealed class ExpenseRepository(LocalDbContext db) : IExpenseRepository
{
    public async Task<Expense?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Expenses.Local.FirstOrDefault(e => e.Id == id) ?? await db.Expenses.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Expense>> ListAsync(Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
        await db.Expenses.AsNoTracking().Where(e => e.BranchId == branchId && e.SpentOn >= from && e.SpentOn <= to)
            .OrderByDescending(e => e.OccurredAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<Guid>> ListLinkedMovementsAsync(IReadOnlyCollection<Guid> cashMovementIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cashMovementIds);
        var result = new HashSet<Guid>();
        foreach (var chunk in cashMovementIds.Distinct().Chunk(500))
        {
            var ids = chunk.Select(x => (Guid?)x).ToArray();
            foreach (var id in await db.Expenses.AsNoTracking().Where(e => ids.Contains(e.CashMovementId)).Select(e => e.CashMovementId!.Value)
                         .ToListAsync(cancellationToken))
            {
                result.Add(id);
            }
        }

        foreach (var e in db.Expenses.Local.Where(e => e.CashMovementId is { } m && cashMovementIds.Contains(m)))
        {
            result.Add(e.CashMovementId!.Value);
        }

        return result;
    }

    public void Add(Expense expense) => db.Expenses.Add(expense);
}

internal sealed class ExpenseSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : IExpenseSettingsRepository
{
    internal const string Key = "expenses";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ExpenseSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? ExpenseSettings.Default
            : JsonSerializer.Deserialize<ExpenseSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt expense settings.");
    }

    public async Task SaveAsync(Guid tenantId, ExpenseSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var saved = await db.BusinessSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Key == Key)
            .Select(s => (int?)s.Version)
            .MaxAsync(cancellationToken) ?? 0;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).Select(s => s.Version).DefaultIfEmpty(0).Max();
        var now = clock.UtcNow;
        db.BusinessSettings.Add(new BusinessSettingRecord
        {
            Id = ids.NewId(),
            TenantId = tenantId,
            Key = Key,
            Value = JsonSerializer.Serialize(settings, Json),
            Version = Math.Max(saved, staged) + 1,
            EffectiveFrom = now,
            CreatedAt = now,
            CreatedBy = changedBy,
        });
    }
}
