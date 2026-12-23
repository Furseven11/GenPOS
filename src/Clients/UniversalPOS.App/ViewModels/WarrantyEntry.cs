using CommunityToolkit.Mvvm.ComponentModel;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>The warranty boxes of a product or category (docs/SPRINT-14.md §2): days to swap, months, and who handles a claim.</summary>
public sealed partial class WarrantyEntry : ObservableObject
{
    private static readonly WarrantyBy[] Handlers = Enum.GetValues<WarrantyBy>();

    public IReadOnlyList<string> Who { get; } = Handlers.Select(WarrantyTerms.Name).ToList();

    [ObservableProperty]
    public partial string ReplaceDays { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Months { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int WhoIndex { get; set; }

    public void Show(WarrantyTerms? terms)
    {
        ReplaceDays = terms is null ? string.Empty : Numbers.Quantity(terms.ReplaceDays);
        Months = terms is null ? string.Empty : Numbers.Quantity(terms.Months);
        WhoIndex = Math.Max(0, Array.IndexOf(Handlers, terms?.By ?? WarrantyBy.Store));
    }

    /// <summary>False when a box holds something other than a whole number. Both blank = nothing set.</summary>
    public bool TryRead(out int? days, out int? months, out WarrantyBy? by)
    {
        by = Handlers[Math.Clamp(WhoIndex, 0, Handlers.Length - 1)];
        months = null;
        return TryWhole(ReplaceDays, out days) && TryWhole(Months, out months);
    }

    private static bool TryWhole(string text, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!Numbers.TryParse(text, out var n) || n < 0 || n > 9999 || n != Math.Floor(n))
        {
            return false;
        }

        value = (int)n;
        return true;
    }
}
