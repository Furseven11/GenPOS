using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Customers;

/// <summary>A ledger line as aging needs it. <paramref name="Day"/> is the store-local day of the line.</summary>
public sealed record AgingLine(Guid Id, CustomerTransactionType Type, Money Amount, DateOnly Day, DateOnly? DueDate, Guid? ReversalOfId);

/// <summary>Unpaid utang by age. <see cref="Advance"/> is money paid ahead that no charge has used yet.</summary>
public sealed record AgingResult(Money Current, Money Days1To30, Money Days31To60, Money Days61To90, Money Over90, Money Advance,
    DateOnly? OldestUnpaidDue)
{
    public static AgingResult Empty { get; } = new(Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, null);

    public Money Owed => Current + Days1To30 + Days31To60 + Days61To90 + Over90;

    /// <summary>Utang past its due date.</summary>
    public Money PastDue => Days1To30 + Days31To60 + Days61To90 + Over90;
}

/// <summary>
/// Ages a customer's utang: reversals cancel the line they reverse, other credits (payments, negative adjustments) pay the
/// oldest charges first. Days count from the due date when there is one, else from the charge date.
/// </summary>
public static class CustomerAging
{
    public static AgingResult Compute(IEnumerable<AgingLine> lines, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var ordered = lines.OrderBy(l => l.Day).ToList();
        var debits = ordered.Where(l => l.Amount > Money.Zero)
            .Select(l => new Open(l.Id, l.DueDate ?? l.Day, l.Amount.Amount))
            .ToList();
        var byId = debits.ToDictionary(d => d.Id);
        var credit = 0m;
        foreach (var l in ordered.Where(l => l.Amount < Money.Zero))
        {
            var amount = -l.Amount.Amount;
            if (l.ReversalOfId is { } target && byId.TryGetValue(target, out var reversed))
            {
                var used = Math.Min(reversed.Remaining, amount);
                reversed.Remaining -= used;
                amount -= used;
            }

            credit += amount;
        }

        foreach (var d in debits.OrderBy(d => d.Due))
        {
            var used = Math.Min(d.Remaining, credit);
            d.Remaining -= used;
            credit -= used;
        }

        decimal current = 0, b30 = 0, b60 = 0, b90 = 0, over = 0;
        DateOnly? oldest = null;
        foreach (var d in debits.Where(d => d.Remaining > 0))
        {
            oldest = oldest is null || d.Due < oldest ? d.Due : oldest;
            var days = today.DayNumber - d.Due.DayNumber;
            switch (days)
            {
                case <= 0:
                    current += d.Remaining;
                    break;
                case <= 30:
                    b30 += d.Remaining;
                    break;
                case <= 60:
                    b60 += d.Remaining;
                    break;
                case <= 90:
                    b90 += d.Remaining;
                    break;
                default:
                    over += d.Remaining;
                    break;
            }
        }

        return new AgingResult(new Money(current), new Money(b30), new Money(b60), new Money(b90), new Money(over), new Money(credit), oldest);
    }

    private sealed class Open(Guid id, DateOnly due, decimal remaining)
    {
        public Guid Id { get; } = id;

        public DateOnly Due { get; } = due;

        public decimal Remaining { get; set; } = remaining;
    }
}

/// <summary>Why a charge needs a manager.</summary>
public enum CreditIssue
{
    OverLimit = 1,
    Blocked = 2,
    PastDue = 3,
}

/// <summary>The credit check made before a sale is charged to an account.</summary>
public static class CreditRules
{
    /// <param name="balance">Current balance at the store (negative = advance).</param>
    /// <param name="charge">The new charge.</param>
    /// <param name="hasPastDue">Utang past its due date (customers with terms only).</param>
    public static IReadOnlyList<CreditIssue> Check(Customer customer, Money balance, Money charge, bool hasPastDue)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (customer.Status == CustomerStatus.Inactive)
        {
            throw new DomainException($"{customer.Name} is inactive. Make the customer active first.");
        }

        var issues = new List<CreditIssue>();
        if (balance + charge > customer.CreditLimit)
        {
            issues.Add(CreditIssue.OverLimit);
        }

        if (customer.Status == CustomerStatus.Blocked)
        {
            issues.Add(CreditIssue.Blocked);
        }

        if (hasPastDue)
        {
            issues.Add(CreditIssue.PastDue);
        }

        return issues;
    }

    /// <summary>Credit the customer can still use (limit minus balance, never below zero; an advance adds to it).</summary>
    public static Money Available(Customer customer, Money balance)
    {
        ArgumentNullException.ThrowIfNull(customer);
        var left = customer.CreditLimit - balance;
        return left.IsNegative ? Money.Zero : left;
    }
}
