using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.App.ViewModels;

/// <summary>One special-discount type (SC, PWD, solo parent ...) with its rates, editable.</summary>
public sealed partial class DiscountRuleRow(SpecialDiscountRule rule) : ObservableObject
{
    public SpecialDiscountRule Rule { get; } = rule;

    public string Title => $"{Rule.Code} · {Rule.Name}";

    [ObservableProperty]
    public partial bool Enabled { get; set; } = rule.Enabled;

    [ObservableProperty]
    public partial string QualifiedPercent { get; set; } = Numbers.Quantity(rule.QualifiedPercent);

    [ObservableProperty]
    public partial string BnpcPercent { get; set; } = Numbers.Quantity(rule.BnpcPercent);

    [ObservableProperty]
    public partial string BnpcWeeklyCap { get; set; } = Numbers.Quantity(rule.BnpcWeeklyCap);

    [ObservableProperty]
    public partial string EffectiveFrom { get; set; } = rule.EffectiveFrom?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
}

/// <summary>
/// This terminal's BIR registration (seller, accreditation, PTU, MIN) and the special-discount settings. Until every
/// field is filled in, receipts keep the "not yet registered" header.
/// </summary>
public sealed partial class BirRegistrationViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<DiscountRuleRow> Rules { get; } = [];

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsComplete { get; set; }

    /// <summary>Registered receipts were printed: clearing needs the BIR's cancellation letter.</summary>
    private bool _protected;

    [ObservableProperty]
    public partial string SellerName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SellerAddress { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNonVat))]
    public partial bool VatRegistered { get; set; } = true;

    public bool IsNonVat => !VatRegistered;

    /// <summary>Non-VAT sellers: off means every sale prints as EXEMPT (e.g. the 8% income tax option).</summary>
    [ObservableProperty]
    public partial bool PercentageTax { get; set; } = true;

    [ObservableProperty]
    public partial string Tin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BusinessStyle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SupplierName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SupplierAddress { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SupplierTin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AccreditationNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AccreditationValidFrom { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AccreditationValidUntil { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PtuNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PtuDate { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Min { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SerialNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FooterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BuyerThreshold { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReturnWindowDays { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var data = await RunAsync(async (sp, _) =>
        {
            var view = await sp.GetRequiredService<BirRegistrationHandler>().GetAsync();
            var settings = await sp.GetRequiredService<ComplianceSettingsHandler>().GetAsync();
            return (view, settings);
        });
        if (data.view is null || data.settings is null)
        {
            return;
        }

        Show(data.view);
        Rules.Clear();
        foreach (var rule in data.settings.Rules)
        {
            Rules.Add(new DiscountRuleRow(rule));
        }

        BuyerThreshold = Numbers.Quantity(data.settings.BuyerDetailsThreshold);
        ReturnWindowDays = data.settings.ReturnWindowDays.ToString(CultureInfo.InvariantCulture);
    }

    private void Show(BirRegistrationView view)
    {
        IsComplete = view.IsComplete;
        _protected = view.Protected;
        StatusText = view.IsComplete
            ? $"Registered since {view.EffectiveFrom?.ToLocalTime():MMM d, yyyy h:mm tt}. Receipts use the registered layout."
            : "Not registered: receipts keep the \"not yet registered with BIR\" header until every field below is filled in."
              + (view.Missing.Count > 0 ? $"\nStill missing: {string.Join(", ", view.Missing)}." : string.Empty);
        if (view.Stopped)
        {
            StatusText = "The BIR registration was cancelled. This counter can't sell until the new details are complete."
                         + (view.Missing.Count > 0 ? $"\nStill missing: {string.Join(", ", view.Missing)}." : string.Empty);
        }

        if (view.Notice is not null)
        {
            StatusText += "\n" + view.Notice;
        }

        StatusText += $"\nTerminal id: {view.DeviceId}";
        var d = view.Details;
        if (d is null)
        {
            return;
        }

        SellerName = d.SellerName;
        SellerAddress = d.SellerAddress;
        VatRegistered = d.VatRegistered;
        PercentageTax = d.PercentageTax;
        Tin = d.Tin;
        BusinessStyle = d.BusinessStyle ?? string.Empty;
        SupplierName = d.SupplierName;
        SupplierAddress = d.SupplierAddress;
        SupplierTin = d.SupplierTin;
        AccreditationNumber = d.AccreditationNumber;
        AccreditationValidFrom = Date(d.AccreditationValidFrom);
        AccreditationValidUntil = Date(d.AccreditationValidUntil);
        PtuNumber = d.PtuNumber;
        PtuDate = Date(d.PtuDate);
        Min = d.Min;
        SerialNumber = d.SerialNumber;
        FooterText = d.FooterText ?? string.Empty;
    }

    private static string Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    private bool TryDate(string text, string label, out DateOnly? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            value = date;
            return true;
        }

        ErrorMessage = $"{label}: pick the date from the calendar.";
        return false;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // The Beta app is for testing only (docs/BETA.md): it can never become a registered terminal.
        if (UniversalPOS.App.Services.AppEdition.IsBeta)
        {
            ErrorMessage = "The Beta app cannot be registered with BIR. Register the live app on the store's device.";
            return;
        }

        if (!TryDate(AccreditationValidFrom, "Accreditation date issued", out var from)
            || !TryDate(AccreditationValidUntil, "Accreditation valid until", out var until)
            || !TryDate(PtuDate, "PTU date", out var ptuDate))
        {
            return;
        }

        static string T(string v) => v.Trim();
        var details = new TerminalRegistrationDetails(T(SellerName), T(SellerAddress), VatRegistered, T(Tin),
            string.IsNullOrWhiteSpace(BusinessStyle) ? null : T(BusinessStyle), T(SupplierName), T(SupplierAddress), T(SupplierTin),
            T(AccreditationNumber), from, until, T(PtuNumber), ptuDate, T(Min), T(SerialNumber),
            string.IsNullOrWhiteSpace(FooterText) ? null : T(FooterText), PercentageTax);
        var view = await RunAsync((sp, approvalId) => sp.GetRequiredService<BirRegistrationHandler>().SaveAsync(
            new SaveBirRegistrationCommand(details, approvalId)));
        if (view is not null)
        {
            Show(view);
            Notify.Show(NoticeKind.Success, view.IsComplete ? "Saved. New receipts use the registered layout." : "Saved. Fill in the missing fields to register.");
        }
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        string? reference = null;
        if (_protected)
        {
            reference = await navigator.PromptAsync("Clear registration",
                "This counter already printed registered receipts. Clear it only after the BIR cancelled its registration. It can't sell again until new details are saved. Enter the reference of the BIR's cancellation letter.",
                "Clear", 100);
            if (string.IsNullOrWhiteSpace(reference))
            {
                return;
            }
        }
        else if (!await navigator.ConfirmAsync("Clear registration",
                "Take the BIR registration off this terminal? New receipts go back to the \"not yet registered\" header. Past receipts keep theirs.",
                "Clear", "Cancel"))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<BirRegistrationHandler>().ClearAsync(approvalId, cancellationReference: reference)))
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Registration cleared.");
        }
    }

    [RelayCommand]
    private async Task SaveDiscountsAsync()
    {
        if (!Numbers.TryParse(BuyerThreshold, out var threshold)
            || !int.TryParse(ReturnWindowDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out var window))
        {
            ErrorMessage = "Enter the buyer-details amount and the return days as numbers.";
            return;
        }

        var rules = new List<SpecialDiscountRule>();
        foreach (var row in Rules)
        {
            if (!Numbers.TryParse(row.QualifiedPercent, out var qualified) || !Numbers.TryParse(row.BnpcPercent, out var bnpc)
                || !Numbers.TryParse(row.BnpcWeeklyCap, out var cap))
            {
                ErrorMessage = $"{row.Title}: enter the rates and the weekly cap as numbers.";
                return;
            }

            if (!TryDate(row.EffectiveFrom, $"{row.Title} from", out var effective))
            {
                return;
            }

            rules.Add(row.Rule with { Enabled = row.Enabled, QualifiedPercent = qualified, BnpcPercent = bnpc, BnpcWeeklyCap = cap, EffectiveFrom = effective });
        }

        var settings = new UniversalPOS.Domain.Compliance.ComplianceSettings(rules, threshold, window);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ComplianceSettingsHandler>().SaveAsync(
                new SaveComplianceSettingsCommand(settings, approvalId))))
        {
            Notify.Show(NoticeKind.Success, "Discount settings saved.");
        }
    }
}
