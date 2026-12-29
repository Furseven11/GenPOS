using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.EServices;

/// <summary>What kind of payment-centre service the store does for a customer (Sprint 08d).</summary>
public enum ServiceKind
{
    /// <summary>Customer gives cash; the store sends the amount from its wallet to the customer's GCash/Maya.</summary>
    CashIn = 1,

    /// <summary>Customer sends money to the store's wallet; the store gives cash.</summary>
    CashOut = 2,

    /// <summary>Customer gives cash; the store sends it to a bank account (InstaPay, PESONet).</summary>
    BankTransfer = 3,

    /// <summary>Mobile, TV or internet prepaid load; the store earns the wallet commission.</summary>
    Load = 4,

    /// <summary>Electric, water, internet and other bills paid through the store's bills app.</summary>
    Bills = 5,
}

/// <summary>A store wallet that holds the float for services: store GCash, Maya, bank account, load wallet, bills app.</summary>
/// <param name="LowBalance">Home shows a warning when the balance falls below this (0 = never).</param>
public sealed record ServiceWalletSetting(string Code, string Name, decimal LowBalance = 0, bool Active = true);

/// <summary>A service the store offers (GCash cash-in, Globe load, MERALCO …), paid from or into one store wallet.</summary>
/// <param name="CommissionPercent">Load only: the discount the load wallet gives, earned on every load.</param>
public sealed record EServiceProvider(string Code, string Name, ServiceKind Kind, string WalletCode, decimal CommissionPercent = 0, bool Active = true);

/// <summary>
/// The store's fee for one kind of service, or for one provider when <see cref="ProviderCode"/> is set.
/// Bracket fee: <see cref="BaseFee"/> up to <see cref="BaseUpTo"/>, then <see cref="StepFee"/> for every <see cref="Step"/> or part of it.
/// Percentage fee (when <see cref="Percent"/> is above zero): that percent of the amount, at least <see cref="Minimum"/>.
/// </summary>
public sealed record ServiceFeeRule(ServiceKind Kind, string? ProviderCode, decimal BaseFee, decimal BaseUpTo, decimal StepFee, decimal Step,
    decimal Percent = 0, decimal Minimum = 0)
{
    public decimal FeeFor(decimal amount)
    {
        if (amount <= 0)
        {
            return 0;
        }

        if (Percent > 0)
        {
            return Math.Max(Minimum, decimal.Round(amount * Percent / 100m, 2, MidpointRounding.AwayFromZero));
        }

        if (amount <= BaseUpTo || StepFee <= 0 || Step <= 0)
        {
            return BaseFee;
        }

        var steps = decimal.Ceiling((amount - BaseUpTo) / Step);
        return BaseFee + (steps * StepFee);
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Kind))
        {
            throw new DomainException("Choose the kind of service for the fee.");
        }

        if (BaseFee < 0 || BaseUpTo < 0 || StepFee < 0 || Step < 0 || Percent < 0 || Minimum < 0)
        {
            throw new DomainException("Fees can't be negative.");
        }

        if (Percent > 50)
        {
            throw new DomainException("A fee percentage above 50 % looks wrong.");
        }

        if (StepFee > 0 && Step <= 0)
        {
            throw new DomainException("Enter the amount each extra fee step covers.");
        }
    }
}

/// <summary>
/// Services settings (business_settings key "services"; versioned and effective-dated like every setting): the store
/// wallets, the providers, the fee table and how cash-out fees are taken. Fees are configuration, never constants.
/// </summary>
/// <param name="CashOutFeeDeducted">Cash-out: the fee is taken from the cash given (customer sends ₱1,000, gets ₱980).</param>
/// <param name="NameRequiredFrom">Customer name is required for services of at least this amount (0 = never required).</param>
public sealed record ServiceSettings(
    IReadOnlyList<ServiceWalletSetting> Wallets,
    IReadOnlyList<EServiceProvider> Providers,
    IReadOnlyList<ServiceFeeRule> Fees,
    bool CashOutFeeDeducted = true,
    decimal NameRequiredFrom = 0)
{
    public static ServiceSettings Default { get; } = new(
    [
        new("GCASH", "Store GCash", 2000m),
        new("MAYA", "Store Maya", 1000m),
        new("BANK", "Store bank / InstaPay", 0m),
        new("LOAD", "Load wallet", 500m),
        new("BILLS", "Bills payment app", 1000m),
    ],
    [
        new("GCASH-IN", "GCash", ServiceKind.CashIn, "GCASH"),
        new("MAYA-IN", "Maya", ServiceKind.CashIn, "MAYA"),
        new("GCASH-OUT", "GCash", ServiceKind.CashOut, "GCASH"),
        new("MAYA-OUT", "Maya", ServiceKind.CashOut, "MAYA"),
        new("INSTAPAY", "InstaPay (any bank)", ServiceKind.BankTransfer, "BANK"),
        new("PESONET", "PESONet (any bank)", ServiceKind.BankTransfer, "BANK"),
        new("GLOBE", "Globe / TM load", ServiceKind.Load, "LOAD"),
        new("SMART", "Smart / TNT load", ServiceKind.Load, "LOAD"),
        new("DITO", "DITO load", ServiceKind.Load, "LOAD"),
        new("GSAT", "GSAT load", ServiceKind.Load, "LOAD"),
        new("CIGNAL", "Cignal prepaid", ServiceKind.Load, "LOAD"),
        new("MERALCO", "MERALCO", ServiceKind.Bills, "BILLS"),
        new("ECOOP", "Electric cooperative", ServiceKind.Bills, "BILLS"),
        new("WATER", "Water district", ServiceKind.Bills, "BILLS"),
        new("INTERNET", "Internet / cable bill", ServiceKind.Bills, "BILLS"),
        new("GOVT", "SSS / Pag-IBIG / PhilHealth", ServiceKind.Bills, "BILLS"),
        new("OTHER-BILL", "Other bills", ServiceKind.Bills, "BILLS"),
    ],
    [
        new(ServiceKind.CashIn, null, 10m, 500m, 10m, 500m),
        new(ServiceKind.CashOut, null, 10m, 500m, 10m, 500m),
        new(ServiceKind.BankTransfer, null, 10m, 500m, 10m, 500m),
        new(ServiceKind.Load, null, 0m, 0m, 0m, 0m),
        new(ServiceKind.Bills, null, 10m, 1000m, 5m, 500m),
    ]);

    public static string KindName(ServiceKind kind) => kind switch
    {
        ServiceKind.CashIn => "Cash-in",
        ServiceKind.CashOut => "Cash-out",
        ServiceKind.BankTransfer => "Bank transfer",
        ServiceKind.Load => "Load",
        ServiceKind.Bills => "Bills payment",
        _ => kind.ToString(),
    };

    public EServiceProvider? Provider(string code) =>
        Providers.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase));

    public ServiceWalletSetting? Wallet(string code) =>
        Wallets.FirstOrDefault(w => string.Equals(w.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>The provider's own fee rule if there is one, else the rule for its kind (none = no fee).</summary>
    public ServiceFeeRule? FeeRule(EServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return Fees.FirstOrDefault(f => f.Kind == provider.Kind && string.Equals(f.ProviderCode, provider.Code, StringComparison.OrdinalIgnoreCase))
               ?? Fees.FirstOrDefault(f => f.Kind == provider.Kind && f.ProviderCode is null);
    }

    public decimal FeeFor(EServiceProvider provider, decimal amount) => FeeRule(provider)?.FeeFor(amount) ?? 0m;

    /// <summary>Load commission on <paramref name="amount"/> (0 for other kinds).</summary>
    public static decimal CommissionFor(EServiceProvider provider, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.Kind == ServiceKind.Load && provider.CommissionPercent > 0
            ? decimal.Round(amount * provider.CommissionPercent / 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;
    }

    /// <summary>A code for a new wallet or service, made from its name; <paramref name="taken"/> are the codes in use.</summary>
    public static string NewCode(string name, IEnumerable<string> taken)
    {
        ArgumentNullException.ThrowIfNull(name);
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stem = new string(name.Trim().ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(16).ToArray());
        if (stem.Length == 0)
        {
            stem = "SVC";
        }

        var code = stem;
        for (var i = 2; used.Contains(code); i++)
        {
            code = stem + "-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return code;
    }

    public void Validate()
    {
        if (Wallets.Count == 0)
        {
            throw new DomainException("Keep at least one wallet.");
        }

        foreach (var w in Wallets)
        {
            Guard.Code(w.Code, "Wallet code");
            Guard.Required(w.Name, "Wallet name", 50);
            if (w.LowBalance < 0)
            {
                throw new DomainException("The low-balance warning can't be negative.");
            }
        }

        if (Wallets.Select(w => w.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Wallets.Count)
        {
            throw new DomainException("Each wallet code appears once.");
        }

        foreach (var p in Providers)
        {
            Guard.Code(p.Code, "Service code");
            Guard.Required(p.Name, "Service name", 50);
            if (!Enum.IsDefined(p.Kind))
            {
                throw new DomainException($"{p.Name}: choose the kind of service.");
            }

            if (Wallet(p.WalletCode) is null)
            {
                throw new DomainException($"{p.Name}: choose one of the wallets.");
            }

            if (p.CommissionPercent is < 0 or > 50)
            {
                throw new DomainException($"{p.Name}: the commission must be between 0 and 50 %.");
            }
        }

        if (Providers.Select(p => p.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Providers.Count)
        {
            throw new DomainException("Each service code appears once.");
        }

        foreach (var f in Fees)
        {
            f.Validate();
            if (f.ProviderCode is { } code && Provider(code) is null)
            {
                throw new DomainException($"A fee names the unknown service {code}.");
            }
        }

        if (NameRequiredFrom < 0)
        {
            throw new DomainException("The amount that needs a customer name can't be negative.");
        }
    }
}
