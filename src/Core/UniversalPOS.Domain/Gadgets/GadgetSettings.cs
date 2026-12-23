namespace UniversalPOS.Domain.Gadgets;

/// <summary>Business setting <c>gadgets</c>: the store's own choices for the Computers and gadgets module (docs/SPRINT-14.md §8).</summary>
/// <param name="QuotationDays">How long quoted prices hold when nothing else is chosen.</param>
/// <param name="ReservationDays">Days until pick-up when nothing else is chosen.</param>
/// <param name="DepositRule">The store's rule about cancelled deposits, printed on every deposit slip.</param>
/// <param name="AssemblyProductId">The service item "PC assembly", added to a build with one tap.</param>
/// <param name="LaborProductId">The service item "Repair labor".</param>
/// <param name="AskSalesperson">Ask who sold the items before every payment.</param>
public sealed record GadgetSettings(
    IReadOnlyList<string> Lenders,
    IReadOnlyList<string> Slots,
    int QuotationDays = 7,
    int ReservationDays = 7,
    string DepositRule = GadgetSettings.DefaultDepositRule,
    Guid? AssemblyProductId = null,
    Guid? LaborProductId = null,
    bool AskSalesperson = false)
{
    public const string Key = "gadgets";
    public const string AssemblySku = "PCASSEMBLY";
    public const string LaborSku = "LABOR";
    public const string DefaultDepositRule = "The deposit goes toward the price at pick-up. Ask the store about cancelling.";

    public static GadgetSettings Default { get; } = new(
        ["Home Credit", "BillEase", "Credit card installment"],
        ["Processor", "Motherboard", "Memory", "Graphics card", "Storage", "Power supply", "Case", "Cooler", "Monitor", "Keyboard and mouse", "Other"]);
}
