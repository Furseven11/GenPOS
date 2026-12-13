using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Expenses;

public enum ExpenseStatus
{
    Recorded = 1,
    Voided = 2,
}

/// <summary>Where the money for an expense came from.</summary>
public enum ExpensePaidFrom
{
    /// <summary>Cash from the terminal's drawer: recorded with a cash out in the same transaction.</summary>
    Drawer = 1,

    /// <summary>Owner's pocket, bank, GCash … — the drawer is not touched.</summary>
    Outside = 2,
}

/// <summary>One expense category (business_settings key "expenses").</summary>
public sealed record ExpenseCategory(string Code, string Name, bool Active = true);

/// <summary>Expense categories offered when recording an expense.</summary>
public sealed record ExpenseSettings(IReadOnlyList<ExpenseCategory> Categories)
{
    /// <summary>Category code of Sprint 07 "expense" cash outs that no one has categorised yet.</summary>
    public const string Uncategorised = "UNCAT";

    public static ExpenseSettings Default { get; } = new(
    [
        new("RENT", "Rent"),
        new("UTILITIES", "Utilities"),
        new("SALARIES", "Salaries"),
        new("TRANSPORT", "Transportation"),
        new("SUPPLIES", "Supplies"),
        new("REPAIRS", "Repairs"),
        new("MISC", "Miscellaneous"),
    ]);

    public void Validate()
    {
        if (Categories.Count == 0)
        {
            throw new DomainException("Keep at least one expense category.");
        }

        foreach (var c in Categories)
        {
            Guard.Code(c.Code, "Category code");
            Guard.Required(c.Name, "Category name", 50);
            if (c.Code == Uncategorised)
            {
                throw new DomainException($"{Uncategorised} is reserved.");
            }
        }

        if (Categories.Select(c => c.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Categories.Count)
        {
            throw new DomainException("Each category code appears once.");
        }
    }

    public ExpenseCategory? Find(string code) => Categories.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Money spent to run the store (rent, fares, repairs …). Never edited after saving; a mistake is voided with a reason and
/// recorded again. An expense paid from the drawer points at its cash out (<see cref="CashMovementId"/>).
/// </summary>
public sealed class Expense : Entity, ITenantOwned
{
    public Expense(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, string number, DateOnly spentOn, ExpenseCategory category,
        string description, Money amount, ExpensePaidFrom paidFrom, string? methodName, string? reference, string? photoFile, Guid? cashMovementId,
        DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(category);
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        Number = Guard.Required(number, "Expense number", 30);
        SpentOn = spentOn;
        CategoryCode = Guard.Code(category.Code, "Category");
        CategoryName = Guard.Required(category.Name, "Category name", 50);
        Description = Guard.Required(description, "Description", 200);
        if (amount <= Money.Zero)
        {
            throw new DomainException("The amount must be more than zero.");
        }

        if (amount.Amount != decimal.Round(amount.Amount, 2))
        {
            throw new DomainException("Enter the amount in pesos and centavos.");
        }

        Amount = amount;
        if (!Enum.IsDefined(paidFrom))
        {
            throw new DomainException("Choose where the money came from.");
        }

        PaidFrom = paidFrom;
        if (paidFrom == ExpensePaidFrom.Drawer && cashMovementId is null)
        {
            throw new DomainException("An expense paid from the drawer needs its cash out.");
        }

        MethodName = Guard.Optional(methodName, "Paid with", 50);
        Reference = Guard.Optional(reference, "Reference", 40);
        PhotoFile = Guard.Optional(photoFile, "Photo", 200);
        CashMovementId = cashMovementId;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
        Status = ExpenseStatus.Recorded;
    }

    private Expense() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary><c>EXP-0000000001</c> …, per terminal.</summary>
    public string Number { get; private set; } = null!;

    /// <summary>The store-local day the money was spent (may be before the day it is recorded).</summary>
    public DateOnly SpentOn { get; private set; }

    public string CategoryCode { get; private set; } = null!;

    /// <summary>Snapshot of the category name, so a renamed category keeps old reports readable.</summary>
    public string CategoryName { get; private set; } = null!;

    public string Description { get; private set; } = null!;

    public Money Amount { get; private set; }

    public ExpensePaidFrom PaidFrom { get; private set; }

    /// <summary>Outside the drawer: how it was paid (GCash, bank, owner's cash …).</summary>
    public string? MethodName { get; private set; }

    /// <summary>The supplier's receipt or OR number.</summary>
    public string? Reference { get; private set; }

    /// <summary>File name of the receipt photo in the app's photo folder.</summary>
    public string? PhotoFile { get; private set; }

    public Guid? CashMovementId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public ExpenseStatus Status { get; private set; }

    public DateTimeOffset? VoidedAt { get; private set; }

    public Guid? VoidedBy { get; private set; }

    public string? VoidReason { get; private set; }

    public long RowVersion { get; private set; } = 1;

    /// <summary>
    /// Voids the expense. A drawer expense's cash stays out of the drawer (the cash out happened); put the money back
    /// with a cash in if it was returned.
    /// </summary>
    public void Void(string reason, Guid userId, DateTimeOffset now)
    {
        if (Status == ExpenseStatus.Voided)
        {
            throw new DomainException("This expense is already voided.");
        }

        VoidReason = Guard.Required(reason, "Reason", 200);
        VoidedBy = Guard.NotEmpty(userId, nameof(userId));
        VoidedAt = Guard.Utc(now, nameof(now));
        Status = ExpenseStatus.Voided;
        RowVersion++;
    }
}
