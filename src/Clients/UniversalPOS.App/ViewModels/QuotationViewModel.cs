using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Sync;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>One quotation, PC build or ready-made package (docs/SPRINT-14.md §3): parts by slot, print, sell, take a deposit, copy.</summary>
public sealed partial class QuotationViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    SyncCenter sync,
    ILogger<QuotationViewModel> logger) : AgreedLinesViewModel(runner, navigator)
{
    private Guid? _id;

    /// <summary>What is saved, so leaving for the till saves changes first.</summary>
    private string _saved = string.Empty;

    [ObservableProperty]
    public partial string Heading { get; set; } = "New quotation";

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuotation), nameof(NameHint), nameof(CancelText), nameof(CanMakePackage))]
    public partial bool IsPackage { get; set; }

    public bool IsQuotation => !IsPackage;

    public string NameHint => IsPackage ? "Package name (e.g. Student PC)" : "Title (e.g. Gaming PC)";

    public string CancelText => IsPackage ? "Remove this package" : "Cancel this quotation";

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ValidUntil { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    /// <summary>Prices that no longer hold, or parts that are not in stock.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; set; }

    public bool HasNotice => Notice is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMakePackage))]
    public partial bool IsSaved { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSell), nameof(CanCancel))]
    public partial bool CanEdit { get; set; } = true;

    public bool CanSell => CanEdit;

    public bool CanCancel => CanEdit && IsSaved;

    public bool CanMakePackage => IsSaved && !IsPackage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    public async Task LoadAsync(Guid? id, bool package)
    {
        ServiceText = "Add PC assembly";
        if (await RunAsync((sp, _) => sp.GetRequiredService<GadgetSettingsHandler>().GetAsync()) is { } settings)
        {
            ShowSlots(settings.Slots);
        }

        if (id is { } existing)
        {
            _id = existing;
            await ShowAsync();
            return;
        }

        IsPackage = package;
        Heading = package ? "New package" : "New quotation";
    }

    /// <summary>Back from the till or a reservation: it may be sold now.</summary>
    public Task ReturnAsync() => _id is not null && Signature() == _saved ? ShowAsync() : Task.CompletedTask;

    private async Task ShowAsync()
    {
        if (_id is not { } id || await RunAsync((sp, _) => sp.GetRequiredService<QuotationHandler>().GetAsync(id)) is not { } v)
        {
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        IsPackage = v.Row.IsPackage;
        Heading = $"{(IsPackage ? "Package" : "Quotation")} {v.Row.Number}";
        StatusText = string.Join(" · ", new[] { IsPackage ? null : v.Row.StatusText, v.SaleNumber, v.PreparedBy is null ? null : $"prepared by {v.PreparedBy}",
            v.Row.UpdatedLocal.ToString("MMM d, yyyy", culture) }.Where(x => !string.IsNullOrEmpty(x)));
        Name = v.Row.Title;
        ShowCustomer(v.CustomerId, v.Row.CustomerName, v.Phone);
        Notes = v.Notes ?? string.Empty;
        IsSaved = true;
        CanEdit = v.Row.Status == QuotationStatus.Open;
        OnPropertyChanged(nameof(CanCancel));
        var ended = CanEdit && !v.PricesHold;
        ValidUntil = ended ? string.Empty : Text(v.ValidUntil);
        var notes = new List<string>();
        if (ended && !IsPackage)
        {
            notes.Add($"The prices held until {v.ValidUntil?.ToString("MMM d, yyyy", culture)}. Today's prices are shown; save to renew the quotation.");
        }

        if (CanEdit && v.Short.Count > 0)
        {
            notes.Add("Not enough free stock: " + string.Join(", ", v.Short));
        }

        Notice = notes.Count == 0 ? null : string.Join("\n", notes);
        await ShowLinesAsync(v.Lines, keepPrices: !ended);
        _saved = ended && !IsPackage ? string.Empty : Signature();
    }

    private string Signature() => string.Join("|", new[] { Name, CustomerName, Phone, ValidUntil, Notes }
        .Concat(Rows.Select(r => $"{r.ProductId}/{r.UnitId}/{r.Slot}/{r.QuantityText}/{r.PriceText}")));

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (await WriteAsync())
        {
            Notify.Show(NoticeKind.Success, "Saved.");
        }
    }

    private async Task<bool> WriteAsync()
    {
        if (ReadLines() is not { } lines)
        {
            return false;
        }

        // A build needs no name of its own; the customer's is enough to find it again.
        var title = !string.IsNullOrWhiteSpace(Name) || IsPackage ? Name : string.IsNullOrWhiteSpace(CustomerName) ? "Quotation" : CustomerName;
        var command = new SaveQuotationCommand(_id, IsPackage, title, CustomerId, CustomerName, Phone, Day(ValidUntil), Notes, lines);
        var id = await RunAsync((sp, approvalId) => sp.GetRequiredService<QuotationHandler>().SaveAsync(command with { ApprovalId = approvalId }));
        if (id == Guid.Empty)
        {
            return false;
        }

        _id = id;
        sync.Kick();
        await ShowAsync();
        return !HasError;
    }

    /// <summary>Unsaved changes are saved first, so the till and the printout never show old prices.</summary>
    private async Task<bool> ReadyAsync() => (_id is not null && Signature() == _saved) || !CanEdit || await WriteAsync();

    [RelayCommand]
    private Task SellAsync() => OpenWithAsync(Routes.Till);

    [RelayCommand]
    private Task ReserveAsync() => OpenWithAsync(Routes.Reservation);

    private async Task OpenWithAsync(string route)
    {
        if (await ReadyAsync() && _id is { } id)
        {
            await Navigator.GoToAsync(route, new Dictionary<string, object> { [Routes.QuotationParameter] = id });
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        var width = printerSettings.Get().PaperWidth;
        if (await ReadyAsync() && _id is { } id
            && await RunAsync((sp, _) => sp.GetRequiredService<QuotationHandler>().PrintAsync(id, width)) is { } slip)
        {
            SlipText = DocumentOutput.Text(slip);
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: false);
        }
    }

    [RelayCommand]
    private Task CopyToQuotationAsync() => CopyAsync(asPackage: false, null, "A new quotation at today's prices.");

    [RelayCommand]
    private async Task CopyToPackageAsync()
    {
        var name = await Navigator.PromptAsync("Package name", "How do you want to find it again? (e.g. Student PC)", "Save", 100);
        if (!string.IsNullOrWhiteSpace(name))
        {
            await CopyAsync(asPackage: true, name.Trim(), "Saved as a package.");
        }
    }

    private async Task CopyAsync(bool asPackage, string? title, string message)
    {
        if (_id is not { } id)
        {
            return;
        }

        var copy = await RunAsync((sp, approvalId) => sp.GetRequiredService<QuotationHandler>().CopyAsync(id, asPackage, title, approvalId));
        if (copy == Guid.Empty)
        {
            return;
        }

        _id = copy;
        sync.Kick();
        await ShowAsync();
        Notify.Show(NoticeKind.Success, message);
    }

    [RelayCommand]
    private async Task CancelQuotationAsync()
    {
        if (_id is { } id && await Navigator.ConfirmAsync(CancelText, "It can still be opened from the finished ones and copied.", "Yes", "Keep it")
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<QuotationHandler>().CancelAsync(id, approvalId)))
        {
            sync.Kick();
            await Navigator.BackAsync();
        }
    }
}
