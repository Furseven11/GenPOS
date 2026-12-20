using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Expenses;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Expenses;

namespace UniversalPOS.App.ViewModels;

public sealed record ExpenseListRow(ExpenseRow Expense)
{
    public string Title => $"{Expense.Description} · {Numbers.Money(Expense.Amount)}" + (Expense.Status == ExpenseStatus.Voided ? " · VOIDED" : string.Empty);

    public string Detail => $"{Expense.SpentOn:MMM d} · {Expense.CategoryName} · {Expense.PaidWith}"
                            + (Expense.Reference is null ? string.Empty : $" · {Expense.Reference}") + $" · {Expense.Number} · {Expense.UserName}"
                            + (Expense.VoidReason is null ? string.Empty : $" · {Expense.VoidReason}");

    public bool CanVoid => Expense.Status == ExpenseStatus.Recorded;
}

public sealed record LooseExpenseRow(UncategorisedExpense Expense)
{
    public string Title => $"{Expense.Note ?? "Cash out"} · {Numbers.Money(Expense.Amount)}";

    public string Detail => $"{Expense.LocalTime:MMM d h:mm tt} · {Expense.SlipNumber} · {Expense.UserName} · needs a category";
}

/// <summary>Expenses of a period with totals per category; record one (from the drawer or paid outside), categorise old cash outs, void.</summary>
public sealed partial class ExpensesViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<ExpensesViewModel> logger) : PageViewModel(runner)
{
    private static readonly (string Title, ReportPeriod Period)[] PeriodOptions =
    [
        ("This month", ReportPeriod.ThisMonth), ("Today", ReportPeriod.Today), ("Yesterday", ReportPeriod.Yesterday), ("Last 7 days", ReportPeriod.Last7Days),
        ("Last 30 days", ReportPeriod.Last30Days),
    ];

    private IReadOnlyList<ExpenseCategory> _categories = [];
    private ReceiptDocument? _slip;

    public IReadOnlyList<string> Periods { get; } = PeriodOptions.Select(p => p.Title).ToList();

    public IReadOnlyList<string> PaidFromOptions { get; } = ["Cash from the drawer", "Paid outside the drawer"];

    public ObservableCollection<ExpenseListRow> Rows { get; } = [];

    public ObservableCollection<LooseExpenseRow> Loose { get; } = [];

    public ObservableCollection<string> CategoryNames { get; } = [];

    [ObservableProperty]
    public partial string SelectedPeriod { get; set; } = "This month";

    partial void OnSelectedPeriodChanged(string value) => _ = LoadAsync();

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ByCategory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SpentOn { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? SelectedCategory { get; set; }

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Amount { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOutside))]
    public partial string PaidFrom { get; set; } = "Cash from the drawer";

    public bool IsOutside => PaidFrom == PaidFromOptions[1];

    [ObservableProperty]
    public partial string MethodName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Reference { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    [RelayCommand]
    public async Task LoadAsync()
    {
        var period = PeriodOptions.FirstOrDefault(p => p.Title == SelectedPeriod).Period;
        var result = await RunAsync(async (sp, _) =>
        {
            var (from, to) = await sp.GetRequiredService<ReportsHandler>().ResolveAsync(period == 0 ? ReportPeriod.ThisMonth : period);
            var today = (await sp.GetRequiredService<ReportsHandler>().ResolveAsync(ReportPeriod.Today)).From;
            var handler = sp.GetRequiredService<ExpenseHandler>();
            return (await handler.ListAsync(from, to), await handler.GetSettingsAsync(), today);
        });
        if (result.Item1 is not { } list)
        {
            return;
        }

        _categories = result.Item2!.Categories.Where(c => c.Active).ToList();
        CategoryNames.Clear();
        foreach (var c in _categories)
        {
            CategoryNames.Add(c.Name);
        }

        SelectedCategory ??= CategoryNames.FirstOrDefault();
        if (string.IsNullOrEmpty(SpentOn))
        {
            SpentOn = result.today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        Summary = $"Expenses: {Numbers.Money(list.Total)}";
        ByCategory = string.Join(" · ", list.ByCategory.Select(c => $"{c.Name} {Numbers.Money(c.Amount)}"));
        Rows.Clear();
        foreach (var r in list.Rows)
        {
            Rows.Add(new ExpenseListRow(r));
        }

        Loose.Clear();
        foreach (var u in list.Uncategorised)
        {
            Loose.Add(new LooseExpenseRow(u));
        }
    }

    [RelayCommand]
    private async Task RecordAsync()
    {
        SlipText = null;
        if (!Numbers.TryParse(Amount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Type the amount.";
            return;
        }

        if (_categories.FirstOrDefault(c => c.Name == SelectedCategory) is not { } category)
        {
            ErrorMessage = "Choose a category.";
            return;
        }

        if (!DateOnly.TryParseExact(SpentOn.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            ErrorMessage = "Pick the date from the calendar.";
            return;
        }

        var outside = IsOutside;
        var command = new RecordExpenseCommand(day, category.Code, Description, amount, outside ? ExpensePaidFrom.Outside : ExpensePaidFrom.Drawer,
            outside ? (string.IsNullOrWhiteSpace(MethodName) ? null : MethodName.Trim()) : null,
            string.IsNullOrWhiteSpace(Reference) ? null : Reference.Trim(), null);
        var width = printerSettings.Get().PaperWidth;
        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<ExpenseHandler>().RecordAsync(command with { ApprovalId = approvalId }, width));
        if (result is null)
        {
            return;
        }

        Description = Amount = Reference = string.Empty;
        Notify.Show(NoticeKind.Success, $"Expense {result.Number} was recorded.", "Expense saved");
        if (result.CashSlip is { } slip)
        {
            _slip = slip;
            SlipText = DocumentOutput.Text(slip);
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: true);
        }

        await LoadAsync();
    }

    [RelayCommand]
    private async Task PrintAgainAsync()
    {
        if (_slip is { } slip)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: false);
        }
    }

    [RelayCommand]
    private async Task VoidAsync(ExpenseListRow? row)
    {
        if (row is null || !row.CanVoid)
        {
            return;
        }

        var reason = await navigator.PromptAsync("Void expense", "Why is this expense voided? (Cash taken from the drawer stays a cash out.)", "Void");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var id = row.Expense.Id;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ExpenseHandler>().VoidAsync(new VoidExpenseCommand(id, reason, approvalId))))
        {
            Notify.Show(NoticeKind.Info, "The expense was voided. It stays in the records, marked void.", "Expense voided");
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task CategoriseAsync(LooseExpenseRow? row)
    {
        if (row is null)
        {
            return;
        }

        var chosen = await navigator.ChooseAsync("Category", _categories.Select(c => c.Name).ToList());
        if (_categories.FirstOrDefault(c => c.Name == chosen) is not { } category)
        {
            return;
        }

        var description = await navigator.PromptAsync("Description", "What was it for?", "Save") ?? row.Expense.Note ?? category.Name;
        var id = row.Expense.CashMovementId;
        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<ExpenseHandler>().CategoriseAsync(new CategoriseExpenseCommand(id, category.Code, description, approvalId))) != Guid.Empty)
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        var name = await navigator.PromptAsync("New category", "Name (e.g. Feeds delivery):", "Add", 50);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var code = new string(name.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).Take(20).ToArray());
        await SaveCategoriesAsync(s => s with { Categories = [.. s.Categories, new ExpenseCategory(code, name.Trim())] });
    }

    [RelayCommand]
    private async Task HideCategoryAsync()
    {
        var chosen = await navigator.ChooseAsync("Hide which category?", _categories.Select(c => c.Name).ToList());
        if (_categories.FirstOrDefault(c => c.Name == chosen) is not { } category)
        {
            return;
        }

        await SaveCategoriesAsync(s => s with { Categories = s.Categories.Select(c => c.Code == category.Code ? c with { Active = false } : c).ToList() });
    }

    private async Task SaveCategoriesAsync(Func<ExpenseSettings, ExpenseSettings> change)
    {
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            var handler = sp.GetRequiredService<ExpenseHandler>();
            var settings = change(await handler.GetSettingsAsync());
            await handler.SaveSettingsAsync(new SaveExpenseSettingsCommand(settings, approvalId));
        });
        if (ok)
        {
            SelectedCategory = null;
            await LoadAsync();
        }
    }
}
