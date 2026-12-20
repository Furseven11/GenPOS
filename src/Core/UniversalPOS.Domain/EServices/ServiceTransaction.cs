using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.EServices;

public enum ServiceTransactionStatus
{
    Done = 1,
    Voided = 2,
}

/// <summary>
/// One e-wallet, bank, load or bills service done for a customer. The <see cref="Amount"/> (principal) is the customer's
/// money passing through: it is never a sale. The store's <see cref="Fee"/> is sold as a "Service fee" item
/// (<see cref="FeeSaleId"/>) and the load <see cref="Commission"/> is earned on the wallet. Never edited after saving;
/// a mistake is voided the same day, which puts the drawer and wallet back.
/// </summary>
public sealed class ServiceTransaction : Entity, ITenantOwned
{
    public ServiceTransaction(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, string number, EServiceProvider provider,
        Guid walletId, string? accountProtected, string? accountLast4, string? customerName, Money amount, Money fee, bool feeDeducted,
        Money commission, string? reference, Guid? feeSaleId, string? feeSeriesNumber, DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(provider);
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        Number = Guard.Required(number, "Service number", 30);
        if (!Enum.IsDefined(provider.Kind))
        {
            throw new DomainException("Choose the kind of service.");
        }

        Kind = provider.Kind;
        ProviderCode = Guard.Code(provider.Code, "Service");
        ProviderName = Guard.Required(provider.Name, "Service name", 50);
        WalletId = Guard.NotEmpty(walletId, nameof(walletId));
        WalletCode = Guard.Code(provider.WalletCode, "Wallet");
        AccountProtected = accountProtected;
        AccountLast4 = Guard.Optional(accountLast4, "Account number", 4);
        if (AccountProtected is null)
        {
            throw new DomainException(Kind switch
            {
                ServiceKind.Bills => "Enter the account number on the bill.",
                ServiceKind.Load => "Enter the mobile or account number to load.",
                _ => "Enter the customer's mobile or account number.",
            });
        }

        CustomerName = Guard.Optional(customerName, "Customer name", 100);
        Money[] all = [amount, fee, commission];
        if (all.Any(m => m.Amount != decimal.Round(m.Amount, 2)))
        {
            throw new DomainException("Enter amounts in pesos and centavos.");
        }

        if (amount <= Money.Zero)
        {
            throw new DomainException("The amount must be more than zero.");
        }

        if (fee.IsNegative || commission.IsNegative)
        {
            throw new DomainException("Fees can't be negative.");
        }

        if (commission > amount)
        {
            throw new DomainException("The commission can't be more than the load.");
        }

        if (Kind == ServiceKind.CashOut && feeDeducted && fee >= amount)
        {
            throw new DomainException("The fee must be less than the cash-out amount.");
        }

        if ((fee > Money.Zero) != (feeSaleId is not null))
        {
            throw new DomainException("A service fee needs its sale.");
        }

        Amount = amount;
        Fee = fee;
        FeeDeducted = Kind == ServiceKind.CashOut && feeDeducted;
        Commission = commission;
        Reference = Guard.Optional(reference, "Reference number", 40);
        if (Kind != ServiceKind.Load && Reference is null)
        {
            throw new DomainException("Enter the reference number from the app's confirmation.");
        }

        FeeSaleId = feeSaleId;
        FeeSeriesNumber = Guard.Optional(feeSeriesNumber, "Fee document number", 40);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
        Status = ServiceTransactionStatus.Done;
    }

    private ServiceTransaction() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary><c>SVC-0000000001</c> …, per terminal.</summary>
    public string Number { get; private set; } = null!;

    public ServiceKind Kind { get; private set; }

    public string ProviderCode { get; private set; } = null!;

    /// <summary>Snapshot of the provider name.</summary>
    public string ProviderName { get; private set; } = null!;

    public Guid WalletId { get; private set; }

    public string WalletCode { get; private set; } = null!;

    /// <summary>Customer's mobile/account number, AES-GCM encrypted (personal data).</summary>
    public string? AccountProtected { get; private set; }

    /// <summary>Last 4 digits, for the masked display (•••• 4567).</summary>
    public string? AccountLast4 { get; private set; }

    public string? CustomerName { get; private set; }

    /// <summary>The principal: money sent, cashed out, loaded or paid. Never a sale.</summary>
    public Money Amount { get; private set; }

    /// <summary>The store's fee (sold as a "Service fee" item).</summary>
    public Money Fee { get; private set; }

    /// <summary>Cash-out: the fee was taken from the cash given.</summary>
    public bool FeeDeducted { get; private set; }

    /// <summary>Load: the wallet discount earned.</summary>
    public Money Commission { get; private set; }

    /// <summary>Reference number from the wallet/bills app confirmation.</summary>
    public string? Reference { get; private set; }

    public Guid? FeeSaleId { get; private set; }

    public string? FeeSeriesNumber { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public ServiceTransactionStatus Status { get; private set; }

    public DateTimeOffset? VoidedAt { get; private set; }

    public Guid? VoidedBy { get; private set; }

    public string? VoidReason { get; private set; }

    public long RowVersion { get; private set; } = 1;

    /// <summary>Cash the customer hands over (principal and/or fee).</summary>
    public Money Collect => Kind switch
    {
        ServiceKind.CashOut => FeeDeducted ? Money.Zero : Fee,
        _ => Amount + Fee,
    };

    /// <summary>Cash the store hands to the customer.</summary>
    public Money Give => Kind == ServiceKind.CashOut ? (FeeDeducted ? Amount - Fee : Amount) : Money.Zero;

    /// <summary>The principal's effect on the drawer (the fee goes through its sale): in positive, out negative.</summary>
    public Money PrincipalCash => Kind == ServiceKind.CashOut ? -Amount : Amount;

    /// <summary>The service's effect on its store wallet.</summary>
    public Money WalletEffect => Kind switch
    {
        ServiceKind.CashOut => Amount,
        ServiceKind.Load => -(Amount - Commission),
        _ => -Amount,
    };

    public string MaskedAccount => AccountLast4 is null ? "" : "•••• " + AccountLast4;

    public void Void(string reason, Guid userId, DateTimeOffset now)
    {
        if (Status == ServiceTransactionStatus.Voided)
        {
            throw new DomainException("This service is already voided.");
        }

        VoidReason = Guard.Required(reason, "Reason", 200);
        VoidedBy = Guard.NotEmpty(userId, nameof(userId));
        VoidedAt = Guard.Utc(now, nameof(now));
        Status = ServiceTransactionStatus.Voided;
        RowVersion++;
    }

    /// <summary>The last four characters of a number, digits and letters only (null when shorter than 4).</summary>
    public static string? Last4(string? account)
    {
        var clean = new string((account ?? "").Where(char.IsLetterOrDigit).ToArray());
        return clean.Length < 4 ? null : clean[^4..];
    }
}
