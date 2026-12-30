using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Devices;

/// <summary>How a counter prints receipts.</summary>
public enum CounterPrinterConnection
{
    ScreenOnly = 0,
    Network = 1,

    /// <summary>Paired on the counter itself, so it can only be chosen there.</summary>
    Bluetooth = 2,

    /// <summary>Installed on the counter's own PC (USB), so it can only be chosen there.</summary>
    ThisPc = 3,
}

/// <param name="Name">The name of a Bluetooth or USB printer, only to show it.</param>
/// <param name="Paper">Width in millimetres: 58 or 80.</param>
public sealed record CounterPrinter(CounterPrinterConnection Connection, string? Host, int Port, string? Name, int Paper, bool OpenDrawer)
{
    public const int HostMaxLength = 100;

    /// <summary>A Bluetooth or USB printer is connected at the counter; the portal can keep it but not choose it.</summary>
    public bool IsChosenOnCounter => Connection is CounterPrinterConnection.Bluetooth or CounterPrinterConnection.ThisPc;

    public void Validate()
    {
        if (!Enum.IsDefined(Connection) || Paper is not (58 or 80) || Port is < 1 or > 65535)
        {
            throw new DomainException("Choose the printer, the paper width (58 or 80 mm) and a port from 1 to 65535.");
        }

        if (Connection == CounterPrinterConnection.Network && (string.IsNullOrWhiteSpace(Host) || Uri.CheckHostName(Host) == UriHostNameType.Unknown))
        {
            throw new DomainException("Type the printer's address, such as 192.168.1.50.");
        }

        if (Host?.Length > HostMaxLength)
        {
            throw new DomainException($"The printer's address has at most {HostMaxLength} characters.");
        }
    }
}

/// <param name="AutoSignInMilliseconds">Pause after the last digit before it signs in by itself; 0 = only with Enter.</param>
public sealed record CounterSignIn(SignInStyle Style, int AutoLockMinutes, int MaxFailedAttempts, int MinPinLength, int ApprovalValidSeconds, int AutoSignInMilliseconds)
{
    /// <summary>The same choices as in Security settings of the app.</summary>
    public static readonly IReadOnlyList<int> AutoSignInChoices = [0, 1000, 1500, 2000];

    public SecuritySettings On(SecuritySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return AutoSignInChoices.Contains(AutoSignInMilliseconds)
            ? new SecuritySettings(MaxFailedAttempts, AutoLockMinutes, MinPinLength, ApprovalValidSeconds, settings.RevokedGraceHours, Style)
            : throw new DomainException("Choose one of the pauses for signing in by itself.");
    }
}

public sealed record CounterCash(bool ShiftRequired, bool SharedDrawer, bool BlindCount, decimal StartingFund, decimal VarianceThreshold)
{
    /// <summary>Far above any real drawer; catches a typing mistake.</summary>
    public const decimal MaxAmount = 1_000_000m;

    public CashSettings On(CashSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (StartingFund > MaxAmount || VarianceThreshold > MaxAmount)
        {
            throw new DomainException($"The amounts are at most ₱{MaxAmount:#,0}.");
        }

        var made = settings with
        {
            ShiftRequired = ShiftRequired, SharedDrawer = SharedDrawer, BlindCount = BlindCount, DefaultStartingFund = StartingFund, VarianceThreshold = VarianceThreshold,
        };
        made.Validate();
        return made;
    }
}

/// <param name="DiscountLimitPercent">The largest discount without a manager.</param>
public sealed record CounterSelling(decimal DiscountLimitPercent, string? ReceiptFooter)
{
    public const int FooterMaxLength = 200;

    public SalesSettings On(SalesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return DiscountLimitPercent is < 0 or > 100 || DiscountLimitPercent != decimal.Round(DiscountLimitPercent, 2)
            ? throw new DomainException("The discount without a manager is 0 to 100 %.")
            : ReceiptFooter?.Length > FooterMaxLength ? throw new DomainException($"The last line of the receipt has at most {FooterMaxLength} characters.")
            : settings with { DiscountLimitPercent = DiscountLimitPercent, ReceiptFooter = ReceiptFooter };
    }
}

/// <summary>Carinderia.</summary>
public sealed record CounterFood(OrderType DefaultOrderType, bool KitchenTickets, bool Tips)
{
    public FoodSettings On(FoodSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var made = settings with { DefaultOrderType = DefaultOrderType, KitchenTickets = KitchenTickets, Tips = Tips };
        made.Validate();
        return made;
    }
}

public sealed record CounterFastFood(int LateMinutes, bool PrintKitchenTickets)
{
    public FastFoodSettings On(FastFoodSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var made = settings with { LateMinutes = LateMinutes, PrintKitchenTickets = PrintKitchenTickets };
        made.Validate();
        return made;
    }
}

public sealed record CounterGadgets(int QuotationDays, int ReservationDays, string DepositRule, bool AskSalesperson)
{
    public const int DepositRuleMaxLength = 500;

    public GadgetSettings On(GadgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return QuotationDays is < 1 or > 365 || ReservationDays is < 1 or > 365 ? throw new DomainException("Days are 1 to 365.")
            : string.IsNullOrWhiteSpace(DepositRule) || DepositRule.Length > DepositRuleMaxLength
                ? throw new DomainException($"Type the rule about deposits, at most {DepositRuleMaxLength} characters.")
            : settings with { QuotationDays = QuotationDays, ReservationDays = ReservationDays, DepositRule = DepositRule, AskSalesperson = AskSalesperson };
    }
}

/// <summary>
/// The settings of one counter that the owner can also change on the portal (docs/SPRINT-40.md). A part that is null is not known to the side that wrote it
/// and changes nothing on the other. Each part knows how it goes over the counter's full settings, so what the portal doesn't show is never touched.
/// </summary>
public sealed record CounterSettings(
    CounterPrinter? Printer,
    CounterSignIn? SignIn,
    CounterCash? Cash,
    CounterSelling? Selling,
    CounterFood? Food,
    CounterFastFood? FastFood,
    CounterGadgets? Gadgets)
{
    public void Validate()
    {
        Printer?.Validate();
        _ = SignIn?.On(SecuritySettings.Default);
        _ = Cash?.On(CashSettings.Default);
        _ = Selling?.On(SalesSettings.Default);
        _ = Food?.On(FoodSettings.Default);
        _ = FastFood?.On(FastFoodSettings.Default);
        _ = Gadgets?.On(GadgetSettings.Default);
    }

    /// <summary>
    /// What this counter has after <paramref name="incoming"/>: a part that is different from <paramref name="known"/>, the last version both sides had, is taken;
    /// a part that only this counter changed meanwhile stays.
    /// </summary>
    public CounterSettings Take(CounterSettings incoming, CounterSettings? known)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        return new CounterSettings(Of(Printer, incoming.Printer, known?.Printer), Of(SignIn, incoming.SignIn, known?.SignIn), Of(Cash, incoming.Cash, known?.Cash),
            Of(Selling, incoming.Selling, known?.Selling), Of(Food, incoming.Food, known?.Food), Of(FastFood, incoming.FastFood, known?.FastFood),
            Of(Gadgets, incoming.Gadgets, known?.Gadgets));

        static T? Of<T>(T? mine, T? theirs, T? both)
            where T : class => theirs is null || theirs.Equals(both) ? mine : theirs;
    }
}
