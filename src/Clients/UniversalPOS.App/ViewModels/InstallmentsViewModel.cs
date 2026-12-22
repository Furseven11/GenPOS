using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Sync;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>A recorded lender payment, or its undoing.</summary>
public sealed record InstallmentStepRow(Guid InstallmentId, Guid Id, string Text, bool CanUndo);

/// <summary>An installment sale and what the lender still owes for it.</summary>
public sealed record InstallmentSaleRow(Guid Id, string Title, string Detail, decimal Balance, IReadOnlyList<InstallmentStepRow> Steps)
{
    public bool IsOwed => Balance > 0;
}

/// <summary>What banks and lenders still owe the store (docs/SPRINT-14.md §5). The store records the money when it arrives.</summary>
public sealed partial class InstallmentsViewModel(CommandRunner runner, INavigator navigator, SyncCenter sync) : PageViewModel(runner)
{
    private const string AllLenders = "All lenders";

    public ObservableCollection<ListRow> Lenders { get; } = [];

    public ObservableCollection<string> LenderNames { get; } = [AllLenders];

    public ObservableCollection<InstallmentSaleRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string OwedText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? SelectedLender { get; set; } = AllLenders;

    [ObservableProperty]
    public partial bool ShowPaid { get; set; }

    /// <summary>The sale being paid; null hides the panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaying))]
    public partial InstallmentSaleRow? Paying { get; set; }

    public bool IsPaying => Paying is not null;

    [ObservableProperty]
    public partial string Amount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Fee { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Reference { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PaidOn { get; set; } = string.Empty;

    partial void OnShowPaidChanged(bool value) => _ = LoadAsync();

    partial void OnSelectedLenderChanged(string? value) => _ = LoadAsync();

    public async Task LoadAsync()
    {
        var lender = SelectedLender is null or AllLenders ? null : SelectedLender;
        var owedOnly = !ShowPaid;
        if (await RunAsync((sp, _) => sp.GetRequiredService<InstallmentHandler>().ListAsync(owedOnly, lender)) is not { } list)
        {
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        OwedText = list.Owed == 0 ? "No lender owes the store anything." : $"Lenders owe {Numbers.Money(list.Owed)}";
        Lenders.Clear();
        foreach (var l in list.Lenders)
        {
            Lenders.Add(new ListRow(Guid.Empty, $"{l.Lender}: {Numbers.Money(l.Owed)}", $"{(l.Sales == 1 ? "1 sale" : $"{l.Sales} sales")} · oldest {l.OldestDays} days"));
            if (!LenderNames.Contains(l.Lender))
            {
                LenderNames.Add(l.Lender);
            }
        }

        Rows.Clear();
        foreach (var r in list.Rows)
        {
            Rows.Add(new InstallmentSaleRow(r.Id, $"{r.Lender} · {Numbers.Money(r.Balance > 0 ? r.Balance : r.Amount)}{(r.Balance > 0 ? string.Empty : " paid")}",
                string.Join(" · ", new[]
                {
                    r.SaleNumber, r.CustomerName, $"{r.Months} months", $"approval {r.ApprovalCode}", r.SoldLocal.ToString("MMM d, yyyy", culture),
                    r.Balance > 0 ? $"{r.AgeDays} days" : null, r.Fees > 0 ? $"fees {Numbers.Money(r.Fees)}" : null,
                }.Where(x => !string.IsNullOrEmpty(x))), r.Balance,
                r.Steps.Select(s => new InstallmentStepRow(r.Id, s.Id, string.Join(" · ", new[]
                {
                    s.LocalTime.ToString("MMM d", culture), $"{s.What} {Numbers.Money(s.Amount)}", s.Fee > 0 ? $"fee {Numbers.Money(s.Fee)}" : null, s.Detail, s.UserName,
                }.Where(x => !string.IsNullOrEmpty(x))), s.CanUndo)).ToList()));
        }
    }

    [RelayCommand]
    private void StartPayment(InstallmentSaleRow row)
    {
        Paying = row;
        Amount = Numbers.Money(row.Balance);
        Fee = Reference = string.Empty;
        PaidOn = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void ClosePayment() => Paying = null;

    [RelayCommand]
    private async Task RecordAsync()
    {
        decimal fee = 0;
        if (Paying is not { } row || !Numbers.TryParse(Amount, out var amount) || (!string.IsNullOrWhiteSpace(Fee) && !Numbers.TryParse(Fee, out fee)))
        {
            ErrorMessage = "Type the amount and the fee as numbers.";
            return;
        }

        DateOnly? day = DateOnly.TryParseExact(PaidOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        var command = new LenderPaidCommand(row.Id, amount, fee, Reference, day);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<InstallmentHandler>().RecordPaidAsync(command with { ApprovalId = approvalId })))
        {
            Paying = null;
            sync.Kick();
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Recorded.");
        }
    }

    [RelayCommand]
    private async Task UndoAsync(InstallmentStepRow step)
    {
        var reason = await navigator.PromptAsync("Undo payment", "Why is this payment undone?", "Undo");
        if (!string.IsNullOrWhiteSpace(reason)
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<InstallmentHandler>().UndoAsync(step.InstallmentId, step.Id, reason, approvalId)))
        {
            sync.Kick();
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Undone.");
        }
    }
}
