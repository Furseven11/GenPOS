using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Customers;

public enum CustomerStatus
{
    Active = 1,

    /// <summary>May still pay and be seen, but a new charge needs a manager.</summary>
    Blocked = 2,

    /// <summary>Hidden from the till; kept because it has history.</summary>
    Inactive = 3,
}

/// <summary>
/// A customer who may buy on credit (utang). Only what credit needs is kept (Data Privacy Act minimisation): no ID
/// numbers or birthdays. Master data shared by the account's stores; balances are per store (<see cref="CustomerAccount"/>).
/// </summary>
public sealed class Customer : AuditableEntity, ITenantOwned
{
    public const int MaxTermsDays = 365;

    public Customer(Guid id, Guid tenantId, string code, string name, string? phone, string? address, string? notes, Money creditLimit,
        int? termsDays, DateTimeOffset createdAt, Guid? createdBy)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Customer code");
        SetDetailsCore(name, phone, address, notes);
        SetCreditCore(creditLimit, termsDays);
        Status = CustomerStatus.Active;
    }

    private Customer() { }

    public Guid TenantId { get; private set; }

    /// <summary>Short code such as <c>C0001</c>, unique in the business.</summary>
    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? Phone { get; private set; }

    public string? Address { get; private set; }

    public string? Notes { get; private set; }

    /// <summary>Most the customer may owe at one store. Zero = cash only (every charge needs a manager).</summary>
    public Money CreditLimit { get; private set; }

    /// <summary>Days to pay a charge; null = no due date (aging counts from the charge date).</summary>
    public int? TermsDays { get; private set; }

    public CustomerStatus Status { get; private set; }

    public bool IsActive => Status != CustomerStatus.Inactive;

    public void SetDetails(string name, string? phone, string? address, string? notes, DateTimeOffset now)
    {
        SetDetailsCore(name, phone, address, notes);
        Touch(now);
    }

    public void SetCredit(Money creditLimit, int? termsDays, DateTimeOffset now)
    {
        SetCreditCore(creditLimit, termsDays);
        Touch(now);
    }

    /// <summary>Takes the cloud's copy (Sprint 10 download). The code never changes; the balance lives in the ledger.</summary>
    public void ApplyRemote(string name, string? phone, string? address, string? notes, Money creditLimit, int? termsDays,
        CustomerStatus status, long rowVersion, DateTimeOffset updatedAt)
    {
        if (!Enum.IsDefined(status))
        {
            throw new DomainException("Unknown customer status.");
        }

        SetDetailsCore(name, phone, address, notes);
        SetCreditCore(creditLimit, termsDays);
        Status = status;
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    public void SetStatus(CustomerStatus status, DateTimeOffset now)
    {
        if (!Enum.IsDefined(status))
        {
            throw new DomainException("Unknown customer status.");
        }

        Status = status;
        Touch(now);
    }

    private void SetDetailsCore(string name, string? phone, string? address, string? notes)
    {
        Name = Guard.Required(name, "Customer name", 100);
        Phone = Guard.Optional(phone, "Phone", 30);
        Address = Guard.Optional(address, "Address", 200);
        Notes = Guard.Optional(notes, "Notes", 300);
    }

    private void SetCreditCore(Money creditLimit, int? termsDays)
    {
        if (creditLimit.IsNegative)
        {
            throw new DomainException("The credit limit can't be negative.");
        }

        if (termsDays is < 1 or > MaxTermsDays)
        {
            throw new DomainException($"Terms are 1 to {MaxTermsDays} days, or empty for none.");
        }

        CreditLimit = new Money(decimal.Round(creditLimit.Amount, 2, MidpointRounding.AwayFromZero));
        TermsDays = termsDays;
    }
}
