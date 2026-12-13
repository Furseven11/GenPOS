using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Compliance;

namespace UniversalPOS.App.ViewModels;

/// <summary>A document in the e-journal list; tap to read its full text.</summary>
public sealed record JournalListRow(EJournalRow Row)
{
    public string Title => $"{Row.DocumentType} {Row.DocumentNumber}";

    public string Detail => $"#{Row.Sequence} · {Row.LocalTime:MMM d, yyyy h:mm tt}";
}

/// <summary>A sale with a special discount, for the discount register.</summary>
public sealed record DiscountListRow(DiscountRegisterRow Row)
{
    public string Title => $"{Row.TypeCode} · {Row.BeneficiaryName} ({Row.MaskedId})";

    public string Detail =>
        $"{Row.LocalTime:MMM d, yyyy h:mm tt} · {Row.SeriesNumber} · gross {Numbers.Money(Row.Gross)} · discount {Numbers.Money(Row.Discount)}"
        + (Row.VatExemption > 0 ? $" · VAT exempt {Numbers.Money(Row.VatExemption)}" : string.Empty)
        + $" · net {Numbers.Money(Row.Net)}";
}

/// <summary>
/// BIR records of this terminal: the e-journal (view, check the chain, export as text or CSV), the running totals
/// (grand total, voids, returns) and the special-discount register.
/// </summary>
public sealed partial class RecordsViewModel(CommandRunner runner, IFileExchange files) : PageViewModel(runner)
{
    private const string AllTypes = "All documents";

    public IReadOnlyList<string> Types { get; } = [AllTypes, "SALE", "VOID", "RETURN", "REPRINT", "PAYMENT", "PAYMENT_VOID", "CASH_IN", "CASH_OUT", "NO_SALE", "X_READING", "Z_READING"];

    public IReadOnlyList<string> DiscountTypes { get; } = ["All types", "SC", "PWD", "SOLO", "NAAC", "MOV"];

    public ObservableCollection<JournalListRow> JournalRows { get; } = [];

    public ObservableCollection<DiscountListRow> DiscountRows { get; } = [];

    [ObservableProperty]
    public partial DateTime? From { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial DateTime? To { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string SelectedType { get; set; } = AllTypes;

    [ObservableProperty]
    public partial string SelectedDiscountType { get; set; } = "All types";

    [ObservableProperty]
    public partial string NumberSearch { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DocumentText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    private (DateOnly From, DateOnly To)? Period()
    {
        var from = DateOnly.FromDateTime(From ?? DateTime.Today);
        var to = DateOnly.FromDateTime(To ?? DateTime.Today);
        if (to < from)
        {
            ErrorMessage = "The end date is before the start date.";
            return null;
        }

        return (from, to);
    }

    private string? TypeFilter => SelectedType == AllTypes ? null : SelectedType;

    private string? DiscountFilter => SelectedDiscountType == DiscountTypes[0] ? null : SelectedDiscountType;

    [RelayCommand]
    private async Task ShowJournalAsync()
    {
        if (Period() is not { } p)
        {
            return;
        }

        var type = TypeFilter;
        var number = string.IsNullOrWhiteSpace(NumberSearch) ? null : NumberSearch.Trim();
        var rows = await RunAsync((sp, approvalId) => sp.GetRequiredService<EJournalHandler>().ListAsync(p.From, p.To, type, number, approvalId));
        if (rows is null)
        {
            return;
        }

        JournalRows.Clear();
        foreach (var r in rows)
        {
            JournalRows.Add(new JournalListRow(r));
        }

        DocumentText = string.Empty;
        SummaryText = rows.Count == 0 ? "No documents in this period." : $"{rows.Count} document(s).";
    }

    [RelayCommand]
    private void OpenDocument(JournalListRow? row) => DocumentText = row?.Row.Text ?? string.Empty;

    [RelayCommand]
    private Task ExportTextAsync() => ExportJournalAsync(ExportFormat.Text);

    [RelayCommand]
    private Task ExportCsvAsync() => ExportJournalAsync(ExportFormat.Csv);

    private async Task ExportJournalAsync(ExportFormat format)
    {
        if (Period() is not { } p)
        {
            return;
        }

        var file = await RunAsync((sp, approvalId) => sp.GetRequiredService<EJournalHandler>().ExportAsync(p.From, p.To, format, approvalId));
        await SaveAsync(file);
    }

    private async Task SaveAsync(ExportFile? file)
    {
        if (file is null)
        {
            return;
        }

        var saved = await RunAsync((_, _) => files.SaveTextFileAsync(file.FileName, file.Content));
        if (saved is not null)
        {
            InfoMessage = $"Saved {file.Count} record(s) to {saved}.";
        }
    }

    [RelayCommand]
    private async Task VerifyAsync()
    {
        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<EJournalHandler>().VerifyAsync(approvalId));
        if (result is null)
        {
            return;
        }

        if (result.IsValid)
        {
            InfoMessage = $"E-journal checked: {result.EntriesChecked} entries, the chain is unbroken.";
        }
        else
        {
            ErrorMessage = $"E-journal check FAILED at entry #{result.FirstBrokenSequence}: {result.Reason}. Do not delete anything; contact support.";
        }
    }

    [RelayCommand]
    private async Task ShowTotalsAsync()
    {
        var t = await RunAsync((sp, approvalId) => sp.GetRequiredService<EJournalHandler>().TotalsAsync(approvalId));
        if (t is null)
        {
            return;
        }

        TotalsText = string.Join('\n',
            $"Grand total (accumulated): {Numbers.Money(t.GrandTotal)}",
            $"Gross sales: {Numbers.Money(t.GrossSales)}",
            $"Regular discounts: {Numbers.Money(t.RegularDiscounts)}",
            $"Special discounts: {Numbers.Money(t.SpecialDiscounts)} · VAT exemptions {Numbers.Money(t.VatExemptions)}",
            $"Vatable sales: {Numbers.Money(t.VatableSales)} · VAT {Numbers.Money(t.Vat)}",
            $"VAT-exempt sales: {Numbers.Money(t.VatExemptSales)} · zero-rated {Numbers.Money(t.ZeroRatedSales)}",
            $"Voids: {Numbers.Money(t.Voids)} ({t.VoidCount}) · returns: {Numbers.Money(t.Returns)} ({t.ReturnCount})",
            $"Sales issued: {t.SalesCount} · last number {t.LastSeriesNumber ?? "none"}",
            t.TotalsMatch ? "Totals match the entries." : "WARNING: the totals do not match the entries. Contact support.");
    }

    [RelayCommand]
    private async Task ShowDiscountsAsync()
    {
        if (Period() is not { } p)
        {
            return;
        }

        var type = DiscountFilter;
        var rows = await RunAsync((sp, approvalId) => sp.GetRequiredService<DiscountRegisterHandler>().ListAsync(p.From, p.To, type, approvalId));
        if (rows is null)
        {
            return;
        }

        DiscountRows.Clear();
        foreach (var r in rows)
        {
            DiscountRows.Add(new DiscountListRow(r));
        }

        SummaryText = rows.Count == 0
            ? "No special-discount sales in this period."
            : $"{rows.Count} sale(s) · discounts {Numbers.Money(rows.Sum(r => r.Discount))} · VAT exempt {Numbers.Money(rows.Sum(r => r.VatExemption))}";
    }

    [RelayCommand]
    private async Task ExportDiscountsAsync()
    {
        if (Period() is not { } p)
        {
            return;
        }

        var type = DiscountFilter;
        var file = await RunAsync((sp, approvalId) => sp.GetRequiredService<DiscountRegisterHandler>().ExportAsync(p.From, p.To, type, approvalId));
        await SaveAsync(file);
    }
}
