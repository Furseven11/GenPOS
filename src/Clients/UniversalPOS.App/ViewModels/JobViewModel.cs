using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Sync;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>What a new claim or repair starts with, when it is opened from a sale or a serial number.</summary>
public sealed record JobStart(JobKind Kind, string? Serial = null, string? ItemName = null, Guid? ProductId = null, string? SaleNumber = null,
    DateOnly? SoldOn = null, string? CustomerName = null);

/// <summary>
/// One warranty claim or repair (docs/SPRINT-14.md §2 and §6): take the unit in, follow it, swap it, bill parts and labour,
/// hand it back. Which buttons show depends on where the job is; the rules are checked again when a step is saved.
/// </summary>
public sealed partial class JobViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    SyncCenter sync,
    ILogger<JobViewModel> logger) : AgreedLinesViewModel(runner, navigator)
{
    private Guid? _id;
    private Guid? _productId;
    private JobView? _job;

    protected override bool TakesSerials => true;

    protected override Task<ServiceItem> ServiceAsync(GadgetSettingsHandler settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.LaborAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpened))]
    public partial bool IsNew { get; set; } = true;

    public bool IsOpened => !IsNew;

    [ObservableProperty]
    public partial string Heading { get; set; } = "New claim";

    // ---- Taking a unit in ----------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRepair))]
    public partial bool IsClaim { get; set; } = true;

    public bool IsRepair => !IsClaim;

    [ObservableProperty]
    public partial string Serial { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ItemName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Problem { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Accessories { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SaleNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SoldOn { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WarrantyUntil { get; set; } = string.Empty;

    /// <summary>What the look-up found ("Sold Dec 1 to Ana · replacement until Dec 31").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFound))]
    public partial string? FoundText { get; set; }

    public bool HasFound => FoundText is not null;

    /// <summary>Not in this store's list: offer to ask the other stores.</summary>
    [ObservableProperty]
    public partial bool CanAskOthers { get; set; }

    partial void OnIsClaimChanged(bool value) => Heading = value ? "New warranty claim" : "New repair";

    // ---- The open job --------------------------------------------------------------------------------------------------

    public ObservableCollection<ListRow> Steps { get; } = [];

    [ObservableProperty]
    public partial string Details { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlert))]
    public partial string? Alert { get; set; }

    public bool HasAlert => Alert is not null;

    [ObservableProperty]
    public partial bool CanCheck { get; set; }

    [ObservableProperty]
    public partial bool CanSend { get; set; }

    [ObservableProperty]
    public partial bool CanTakeBack { get; set; }

    [ObservableProperty]
    public partial bool CanMakeReady { get; set; }

    [ObservableProperty]
    public partial bool CanRelease { get; set; }

    [ObservableProperty]
    public partial bool CanBill { get; set; }

    [ObservableProperty]
    public partial bool CanSwap { get; set; }

    [ObservableProperty]
    public partial bool CanSettle { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    [ObservableProperty]
    public partial bool CanEditLines { get; set; }

    [ObservableProperty]
    public partial string BillText { get; set; } = string.Empty;

    /// <summary>The panel that takes the serial of the unit given to the customer.</summary>
    [ObservableProperty]
    public partial bool ShowSwap { get; set; }

    [ObservableProperty]
    public partial string SwapTitle { get; set; } = string.Empty;

    public SerialBox SwapSerial { get; } = new();

    private Guid? _swapProduct;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    public async Task LoadAsync(Guid? id, JobStart? start)
    {
        ServiceText = "Add repair labor";
        if (id is { } existing)
        {
            _id = existing;
            await ShowAsync();
            return;
        }

        IsClaim = start?.Kind != JobKind.Repair;
        OnIsClaimChanged(IsClaim);
        ItemName = start?.ItemName ?? string.Empty;
        SaleNumber = start?.SaleNumber ?? string.Empty;
        SoldOn = Text(start?.SoldOn);
        ShowCustomer(null, start?.CustomerName, null);
        Serial = start?.Serial ?? string.Empty;
        _productId = start?.ProductId;
        if (Serial.Length > 0)
        {
            await LookUpAsync();
        }
    }

    public Task ReturnAsync() => _id is null ? Task.CompletedTask : ShowAsync();

    private async Task ShowAsync()
    {
        if (_id is not { } id || await RunAsync((sp, _) => sp.GetRequiredService<JobHandler>().GetAsync(id)) is not { } v)
        {
            return;
        }

        _job = v;
        IsNew = false;
        ShowSwap = false;
        var r = v.Row;
        var culture = CultureInfo.CurrentCulture;
        Heading = $"{(r.Kind == JobKind.Claim ? "Claim" : "Repair")} {r.Number}";
        StatusText = r.StatusText + (r.Status == JobStatus.AtSupplier && r.SentTo is { } to ? $" ({to})" : string.Empty);
        Alert = r.Late ? $"Open {r.AgeDays} days. A warranty repair should be finished within 30 days."
            : r.UnitOpen ? "The customer has another unit. The bad unit still has to be settled with the supplier." : null;
        Details = string.Join("\n", new[]
        {
            r.ItemName + (r.Serial is { } sn ? $" · SN {SerialItem.From(sn).Display}" : string.Empty),
            r.CustomerName + (r.Phone is null ? string.Empty : $" · {r.Phone}"),
            $"Problem: {v.Problem}",
            v.Accessories is null ? null : $"Came with: {v.Accessories}",
            v.SaleNumber is null ? null : $"Bought with {v.SaleNumber}" + (v.SoldOn is { } on ? $" on {on.ToString("MMM d, yyyy", culture)}" : string.Empty),
            v.WarrantyText is null ? null : $"Warranty: {v.WarrantyText}",
            v.NewSerial is null ? null : $"New unit given: SN {v.NewSerial}",
            v.BillNumber is null ? null : $"Paid with {v.BillNumber}",
            $"Received {r.OpenedLocal.ToString("MMM d, yyyy h:mm tt", culture)}",
        }.Where(x => x is not null));

        var status = r.Status;
        CanCheck = v.IsOpen && status == JobStatus.Received;
        CanSend = (v.IsOpen && status != JobStatus.AtSupplier) || (!v.IsOpen && r.UnitOpen && status != JobStatus.Cancelled && r.SentTo is null);
        CanTakeBack = v.IsOpen && status == JobStatus.AtSupplier;
        CanMakeReady = v.IsOpen && status is JobStatus.Received or JobStatus.Checking;
        CanRelease = status == JobStatus.Ready && r.Total == 0;
        CanBill = status == JobStatus.Ready && r.Total > 0;
        CanSwap = v.CanReplaceNow && !r.UnitOpen;
        CanSettle = r.UnitOpen;
        CanCancel = v.IsOpen && status != JobStatus.AtSupplier && !r.UnitOpen;
        CanEditLines = v.IsOpen;
        BillText = $"Take payment {Numbers.Money(r.Total)}";
        await ShowLinesAsync(v.Lines);
        Steps.Clear();
        foreach (var s in v.Steps)
        {
            Steps.Add(new ListRow(Guid.Empty, s.What, string.Join(" · ", new[] { s.LocalTime.ToString("MMM d, h:mm tt", culture), s.Detail, s.UserName }
                .Where(x => !string.IsNullOrEmpty(x)))));
        }
    }

    [RelayCommand]
    private void ChooseClaim() => IsClaim = true;

    [RelayCommand]
    private void ChooseRepair() => IsClaim = false;

    /// <summary>Fills the form from the unit's own history.</summary>
    [RelayCommand]
    private async Task LookUpAsync()
    {
        FoundText = null;
        CanAskOthers = false;
        var code = Serial.Split(UnitSerial.Pair)[0].Split(" / ")[0].Trim();
        if (code.Length == 0)
        {
            return;
        }

        if (await RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().FindAsync(code)) is not { } found)
        {
            return;
        }

        if ((found.FirstOrDefault(u => u.CanClaim) ?? found.FirstOrDefault()) is not { } u)
        {
            FoundText = "This serial number is not in this branch's list. Type the details from the receipt or warranty card, or ask the other branches.";
            CanAskOthers = true;
            return;
        }

        _productId = u.ProductId;
        ItemName = u.ProductName;
        SaleNumber = u.SaleNumber ?? string.Empty;
        SoldOn = u.SoldAtLocal is { } at ? Text(DateOnly.FromDateTime(at.DateTime)) : string.Empty;
        if (CustomerName.Length == 0 && u.CustomerName is { } name)
        {
            CustomerName = name;
        }

        FoundText = string.Join(" · ", new[] { u.StateText, u.SaleNumber, u.CustomerName, u.WarrantyText, u.Notice }.Where(x => !string.IsNullOrEmpty(x)));
        if (IsClaim && u is { CanClaim: true, WarrantyCovers: false })
        {
            FoundText += "\nThe warranty is over: open this as a repair.";
        }
    }

    [RelayCommand]
    private async Task AskOthersAsync()
    {
        var code = Serial.Trim();
        if (await RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().FindOnlineAsync(code)) is not { } found)
        {
            return;
        }

        CanAskOthers = false;
        if ((found.FirstOrDefault(u => u.SaleNumber is not null) ?? found.FirstOrDefault()) is not { } u)
        {
            FoundText = "No branch of this business knows this serial number.";
            return;
        }

        ItemName = u.ProductName;
        _productId = u.ProductId;
        SaleNumber = u.SaleNumber ?? string.Empty;
        SoldOn = u.SoldAt is { } at ? Text(DateOnly.FromDateTime(at.LocalDateTime)) : string.Empty;
        WarrantyUntil = Text(u.WarrantyUntil ?? u.ReplaceUntil);
        FoundText = string.Join(" · ", new[] { u.StoreName, u.State, u.SaleNumber }.Where(x => !string.IsNullOrEmpty(x)));
    }

    /// <summary>Links the item to a product of the store, so its warranty terms and stock are known.</summary>
    [RelayCommand]
    private async Task ChooseItemAsync()
    {
        if (await PickProductAsync(ItemName) is { } p)
        {
            _productId = p.Id;
            ItemName = p.Name;
        }
    }

    private async Task<ProductListItem?> PickProductAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            text = await Navigator.PromptAsync("Product", "Type part of its name or its SKU.", "Search") ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var found = (await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().SearchAsync(text.Trim(), null, false, 30, area: BusinessArea.Gadgets)))?.Where(p => p.IsActive).ToList();
        if (found is not { Count: > 0 })
        {
            ErrorMessage ??= "No product matches.";
            return null;
        }

        var names = found.Select(p => $"{p.Name} ({p.Sku})").ToList();
        return await Navigator.ChooseAsync("Product", names) is { } chosen ? found[names.IndexOf(chosen)] : null;
    }

    [RelayCommand]
    private async Task OpenJobAsync()
    {
        var command = new OpenJobCommand(IsClaim ? JobKind.Claim : JobKind.Repair, CustomerName, Phone, ItemName, Serial, Problem, Accessories, CustomerId, _productId,
            SaleNumber, Day(SoldOn), null, Day(WarrantyUntil));
        var id = await RunAsync((sp, approvalId) => sp.GetRequiredService<JobHandler>().OpenAsync(command with { ApprovalId = approvalId }));
        if (id == Guid.Empty)
        {
            return;
        }

        _id = id;
        sync.Kick();
        await ShowAsync();
        Notify.Show(NoticeKind.Success, "Give the customer the printed claim slip.", "Opened");
        await PrintSlipAsync();
    }

    // ---- Steps ---------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private Task CheckAsync() => StepAsync(JobEntryType.Checking, null, null);

    [RelayCommand]
    private async Task SendAsync()
    {
        var party = await Navigator.PromptAsync("Send to supplier", "Which supplier or service center?", "Send", 100);
        if (!string.IsNullOrWhiteSpace(party))
        {
            await StepAsync(JobEntryType.SentToSupplier, null, party.Trim());
        }
    }

    [RelayCommand]
    private Task TakeBackAsync() => NotedAsync(JobEntryType.BackFromSupplier, "Back from supplier", "What did they do? (e.g. replaced the board)");

    [RelayCommand]
    private Task MakeReadyAsync() => StepAsync(JobEntryType.Ready, null, null);

    [RelayCommand]
    private Task AddNoteAsync() => NotedAsync(JobEntryType.Note, "Note", "What happened? (e.g. called the customer)");

    [RelayCommand]
    private Task CancelJobAsync() => NotedAsync(JobEntryType.Cancelled, "Cancel job", "Why? The unit goes back to the customer as it is.");

    private async Task NotedAsync(JobEntryType type, string title, string question)
    {
        if (await Navigator.PromptAsync(title, question, "Save", 300) is { } note && (note.Trim().Length > 0 || type == JobEntryType.BackFromSupplier))
        {
            await StepAsync(type, note.Trim(), null);
        }
    }

    private async Task StepAsync(JobEntryType type, string? note, string? party)
    {
        if (_id is { } id && await RunAsync((sp, approvalId) => sp.GetRequiredService<JobHandler>().StepAsync(new JobStepCommand(id, type, note, party, approvalId))))
        {
            await DoneAsync("Saved.");
        }
    }

    [RelayCommand]
    private async Task SaveLinesAsync()
    {
        if (await WriteLinesAsync())
        {
            await DoneAsync("Parts and labor saved.");
        }
    }

    private async Task<bool> WriteLinesAsync() =>
        _id is { } id && ReadLines(allowNone: true) is { } lines
        && await RunAsync((sp, approvalId) => sp.GetRequiredService<JobHandler>().SetLinesAsync(new JobLinesCommand(id, lines, null, approvalId)));

    /// <summary>Opens Sell with the parts and labour; paying there releases the job.</summary>
    [RelayCommand]
    private Task BillAsync() => _id is { } id
        ? Navigator.GoToAsync(Routes.Till, new Dictionary<string, object> { [Routes.JobParameter] = id })
        : Task.CompletedTask;

    [RelayCommand]
    private async Task ReleaseAsync()
    {
        if (_id is { } id && await Navigator.ConfirmAsync("Hand back", "Nothing is to be paid. Give the unit back to the customer now?", "Hand back", "Not yet")
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<JobHandler>().ReleaseAsync(id, null, approvalId)))
        {
            await DoneAsync("Released to the customer.");
            await PrintSlipAsync();
        }
    }

    // ---- Swap ----------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private Task StartSwapAsync() => OpenSwapAsync(_job?.ProductId);

    [RelayCommand]
    private async Task SwapOtherProductAsync()
    {
        if (await PickProductAsync(string.Empty) is { } p)
        {
            await OpenSwapAsync(p.Id);
        }
    }

    private async Task OpenSwapAsync(Guid? productId)
    {
        if (productId is null)
        {
            productId = (await PickProductAsync(_job?.Row.ItemName ?? string.Empty))?.Id;
        }

        if (productId is not { } pid)
        {
            return;
        }

        var found = await RunAsync(async (sp, _) => new SwapProduct(await sp.GetRequiredService<ProductLookup>().GetDetailsAsync(pid),
            await sp.GetRequiredService<SerialHandler>().InStockAsync(pid)));
        if (found?.Product is not { } product)
        {
            return;
        }

        if (product.Type != ProductType.Stock)
        {
            ErrorMessage = $"{product.Name} is not a stock item.";
            return;
        }

        _swapProduct = pid;
        SwapTitle = $"Give another {product.Name}";
        SwapSerial.Open(product.SerialTracking, null, found.InStock, needed: 1);
        ShowSwap = true;
    }

    [RelayCommand]
    private void CloseSwap() => ShowSwap = false;

    [RelayCommand]
    private async Task SwapAsync()
    {
        if (_id is not { } id || _swapProduct is not { } product)
        {
            return;
        }

        if (SwapSerial.IsOn && SwapSerial.Items.Count != 1)
        {
            ErrorMessage = "Scan the serial number of the one unit you give.";
            return;
        }

        var serial = SwapSerial.IsOn ? SwapSerial.Texts[0] : null;
        if (await Navigator.ConfirmAsync("Replace the unit", "The customer keeps the new unit with the first warranty dates. The bad unit stays here. A manager approves.",
                "Replace", "Cancel")
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<JobHandler>().SwapAsync(new SwapUnitCommand(id, serial, product, null, approvalId))))
        {
            await DoneAsync("Replaced. Stock is updated.");
            await PrintSlipAsync();
        }
    }

    [RelayCommand]
    private async Task SettleAsync()
    {
        const string repaired = "The same unit came back working";
        const string another = "The supplier gave another unit";
        const string none = "No unit came back (credited or written off)";
        if (_id is not { } id || await Navigator.ChooseAsync("What became of the bad unit?", [repaired, another, none]) is not { } answer)
        {
            return;
        }

        var outcome = answer == repaired ? SwapOutcome.Repaired : answer == another ? SwapOutcome.AnotherUnit : SwapOutcome.NoUnit;
        string? serial = null;
        if (outcome == SwapOutcome.AnotherUnit && _job?.ProductHasSerials == true)
        {
            serial = await Navigator.PromptAsync("New unit", "Scan or type the serial number of the unit the supplier gave.", "Save", 121);
            if (string.IsNullOrWhiteSpace(serial))
            {
                return;
            }
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<JobHandler>().SettleAsync(new SettleSwapCommand(id, outcome, serial, null, approvalId))))
        {
            await DoneAsync(outcome == SwapOutcome.NoUnit ? "Settled." : "Settled. The unit is back in stock.");
        }
    }

    private async Task DoneAsync(string message)
    {
        sync.Kick();
        await ShowAsync();
        Notify.Show(NoticeKind.Success, message);
    }

    [RelayCommand]
    private async Task PrintSlipAsync()
    {
        var width = printerSettings.Get().PaperWidth;
        if (_id is { } id && await RunAsync((sp, _) => sp.GetRequiredService<JobHandler>().SlipAsync(id, width)) is { } slip)
        {
            SlipText = DocumentOutput.Text(slip);
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: false);
        }
    }

    private sealed record SwapProduct(ProductDetails? Product, IReadOnlyList<string> InStock);
}
