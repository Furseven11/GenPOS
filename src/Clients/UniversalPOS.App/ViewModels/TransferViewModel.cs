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
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.App.ViewModels;

/// <summary>An item of a draft.</summary>
public sealed record TransferDraftRow(Guid ProductId, Guid UnitId, decimal Quantity, string Title, string Detail, IReadOnlyList<string>? Serials = null);

/// <summary>An item being counted in or settled. The count is typed in the unit the sender chose.</summary>
public sealed partial class TransferCountRow(StockTransferLineView line, string detail) : ObservableObject
{
    private readonly string _allText = Numbers.Quantity(line.Open / line.UnitSize);

    public int LineNumber { get; } = line.LineNumber;

    public Guid ProductId { get; } = line.ProductId;

    public string Title { get; } = line.Name;

    public string Detail { get; } = detail;

    public string UnitCode { get; } = line.UnitCode;

    public string BaseUnitCode { get; } = line.BaseUnitCode;

    public decimal Open { get; } = line.Open;

    [ObservableProperty]
    public partial string Counted { get; set; } = string.Empty;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Counted);

    /// <summary>The units on their way: scan or tap the ones that are here (docs/SPRINT-14.md §1).</summary>
    public SerialBox Serials { get; } = OpenBox(line);

    private static SerialBox OpenBox(StockTransferLineView line)
    {
        var box = new SerialBox();
        if (line.SerialsOpen is { Count: > 0 } open)
        {
            // The kind only matters for new serials; here they come from the sender's list.
            box.Open(SerialTracking.Serial, null, open, onlyChoices: true);
        }

        return box;
    }

    /// <summary>The count follows the scanned units.</summary>
    public void FollowSerials()
    {
        var counted = TryRead(out var q) ? q : 0;
        if (counted < Serials.Items.Count || counted == Serials.Items.Count + 1)
        {
            Counted = Numbers.Quantity(Serials.Items.Count / line.UnitSize);
        }
    }

    public bool HasSerial(string code) => line.SerialsOpen?.Any(s => s.Split(UnitSerial.Pair).Contains(code, StringComparer.OrdinalIgnoreCase)) == true;

    public void All()
    {
        Counted = _allText;
        foreach (var serial in line.SerialsOpen ?? [])
        {
            if (Serials.Items.All(i => i.Text != serial))
            {
                Serials.Add(serial);
            }
        }
    }

    /// <summary>Adds a scanned pack to the count.</summary>
    public void Add(decimal quantityInBase)
    {
        Numbers.TryParse(Counted, out var now);
        Counted = Numbers.Quantity(now + quantityInBase / line.UnitSize);
    }

    /// <summary>In base units. "All" is exact even where the shown number is rounded (a third of a pack).</summary>
    public bool TryRead(out decimal quantityInBase)
    {
        quantityInBase = 0m;
        if (IsEmpty)
        {
            return true;
        }

        if (Counted.Trim() == _allText)
        {
            quantityInBase = line.Open;
            return true;
        }

        if (!Numbers.TryParse(Counted, out var typed) || typed < 0)
        {
            return false;
        }

        quantityInBase = Math.Round(typed * line.UnitSize, 4);
        return true;
    }
}

/// <summary>What happened to the transfer. <paramref name="CanReverse"/> only on a flagged one.</summary>
public sealed record TransferEntryRow(Guid Id, string Title, string Detail, bool CanReverse);

/// <summary>
/// One stock transfer: make and send it here, count it in at the other store, settle what is missing, cancel it, print its
/// slip. Which parts show depends on the transfer's status and on which store this is.
/// </summary>
public sealed partial class TransferViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    SyncCenter sync,
    ILogger<TransferViewModel> logger) : StockPickerViewModel(runner)
{
    public StockProductPicker Picker { get; } = new();

    public ObservableCollection<Option> Stores { get; } = [];

    public ObservableCollection<TransferDraftRow> Lines { get; } = [];

    /// <summary>Serials of the item being added to the draft.</summary>
    public SerialBox LineSerials { get; } = new();

    public ObservableCollection<ListRow> SentLines { get; } = [];

    public ObservableCollection<TransferCountRow> Counts { get; } = [];

    public ObservableCollection<TransferEntryRow> Entries { get; } = [];

    [ObservableProperty]
    public partial Guid? TransferId { get; set; }

    [ObservableProperty]
    public partial string Heading { get; set; } = "New transfer";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubheading))]
    public partial string Subheading { get; set; } = string.Empty;

    public bool HasSubheading => Subheading.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; set; } = string.Empty;

    public bool HasProblem => Problem.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSent), nameof(CanDelete))]
    public partial bool IsDraft { get; set; } = true;

    public bool IsSent => !IsDraft;

    public bool CanDelete => IsDraft && TransferId is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCounting), nameof(CountTitle), nameof(CountHint))]
    public partial bool CanReceive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCounting), nameof(CountTitle), nameof(CountHint))]
    public partial bool CanSettle { get; set; }

    [ObservableProperty]
    public partial bool CanPutBack { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    public bool IsCounting => CanReceive || CanSettle;

    public string CountTitle => CanReceive ? "Count what arrived" : "Settle what is missing";

    public string CountHint => CanReceive
        ? "Scan the items or type how many arrived. If everything is there, tap All arrived."
        : "Put back goods that never left this store. Record the rest as a loss.";

    [ObservableProperty]
    public partial string ScanText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? SelectedStore { get; set; }

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EntryNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LineQuantity { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    public bool HasEntries => Entries.Count > 0;

    partial void OnTransferIdChanged(Guid? value) => OnPropertyChanged(nameof(CanDelete));

    public async Task LoadAsync(Guid? id)
    {
        var stores = await RunAsync((sp, _) => sp.GetRequiredService<StockTransferQueries>().OtherStoresAsync());
        Stores.Clear();
        foreach (var s in stores ?? [])
        {
            Stores.Add(new Option(s.Id, s.Name));
        }

        if (id is { } existing)
        {
            await ShowAsync(existing);
        }
        else
        {
            SelectedStore = Stores.Count == 1 ? Stores[0] : null;
        }
    }

    private async Task ShowAsync(Guid id)
    {
        if (await RunAsync((sp, _) => sp.GetRequiredService<StockTransferQueries>().GetAsync(id)) is not { } v)
        {
            return;
        }

        TransferId = v.Id;
        IsDraft = v.Status == StockTransferStatus.Draft;
        Notes = v.Notes ?? string.Empty;
        SelectedStore = Stores.FirstOrDefault(s => s.Id == v.ToBranchId);
        Heading = v.Number is null ? "Transfer draft" : $"Transfer {v.Number}";
        Subheading = IsDraft
            ? string.Empty
            : string.Join("\n", new[]
            {
                $"{StockTransferQueries.StatusText(v.Status)}: {v.FromStore} to {v.ToStore}",
                $"Sent {v.SentAt?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}" + (v.SentByName is { } by ? $" by {by}" : string.Empty)
                    + (v.Value is { } value ? $" · value {Numbers.Money(value)}" : string.Empty),
                v.Notes,
            }.Where(x => !string.IsNullOrEmpty(x)));
        Problem = v.Problem switch
        {
            StockTransferProblem.ReceivedTwice => "More was received than was sent, usually because two devices received it. A manager takes one receipt back below, on the device that recorded it.",
            StockTransferProblem.ReceivedAfterCancel => "The sending store cancelled this transfer before the receipt arrived. A manager takes the receipt back below, on the device that recorded it.",
            _ => string.Empty,
        };
        CanReceive = v.CanReceive;
        CanSettle = v.CanSettle;
        CanPutBack = v.CanPutBack;
        CanCancel = v.CanCancel;

        Lines.Clear();
        SentLines.Clear();
        Counts.Clear();
        foreach (var l in v.Lines)
        {
            if (IsDraft)
            {
                Lines.Add(Draft(l.ProductId, l.UnitId, l.Sent / l.UnitSize, l.Name, l.Sku, l.UnitCode, l.Serials));
                continue;
            }

            SentLines.Add(new ListRow(Guid.Empty, l.Name, string.Join(" · ", new[]
            {
                "Sent " + l.Text(l.Sent),
                l.Received != 0 ? "arrived " + l.Text(l.Received) : string.Empty,
                l.PutBack > 0 ? "put back " + l.Text(l.PutBack) : string.Empty,
                l.Lost > 0 ? "lost " + l.Text(l.Lost) : string.Empty,
            }.Where(x => x.Length > 0)) + (l.Serials is { Count: > 0 } ? "\nSN " + string.Join(", ", l.Serials.Select(s => SerialItem.From(s).Display)) : string.Empty)));
            if (IsCounting && l.Open > 0)
            {
                var row = new TransferCountRow(l, (CanReceive ? "Expected " : "Missing ") + l.Text(l.Open));
                if (CanSettle)
                {
                    row.All();
                }

                row.Serials.Changed += (_, _) => row.FollowSerials();
                Counts.Add(row);
            }
        }

        Entries.Clear();
        foreach (var e in v.Entries)
        {
            var title = EntryTitle(e.Type) + (e.IsReversed ? " (taken back)" : e.MoreComing ? " (the rest is coming)" : string.Empty);
            Entries.Add(new TransferEntryRow(e.Id, title, string.Join(" · ", new[]
            {
                e.OccurredAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), e.UserName, e.Quantities, e.Note,
            }.Where(x => !string.IsNullOrEmpty(x))), e.CanReverse));
        }

        OnPropertyChanged(nameof(HasEntries));
    }

    private static string EntryTitle(StockTransferEntryType type) => type switch
    {
        StockTransferEntryType.Receipt => "Received",
        StockTransferEntryType.ReceiptReversal => "Receipt taken back",
        StockTransferEntryType.PutBack => "Put back into stock",
        StockTransferEntryType.Loss => "Recorded as a loss",
        _ => "Cancelled",
    };

    // ---- Draft -------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private Task FindProductAsync() => FindAsync(Picker);

    [RelayCommand]
    private Task ChooseResultAsync(ListRow row) => ChooseAsync(Picker, row);

    protected override void OnChosen(StockProductPicker picker)
    {
        LineQuantity = string.Empty;
        _ = OpenSerialsAsync(picker.Product!);
    }

    private async Task OpenSerialsAsync(ProductDetails product)
    {
        if (AppChrome.Current?.Modules.Gadgets != true || product.SerialTracking == SerialTracking.None)
        {
            LineSerials.Close();
            return;
        }

        LineSerials.Changed -= OnSerialsChanged;
        LineSerials.Changed += OnSerialsChanged;
        LineSerials.Open(product.SerialTracking);
        Picker.SelectedUnit = Picker.Units.FirstOrDefault(u => u.Id == product.BaseUnitId) ?? Picker.SelectedUnit;
        var (units, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().InStockAsync(product.Id));
        if (Picker.Product?.Id == product.Id)
        {
            LineSerials.Offer(units ?? []);
        }
    }

    private void OnSerialsChanged(object? sender, EventArgs e)
    {
        var size = Picker.Product?.Units.FirstOrDefault(u => u.UnitId == Picker.SelectedUnit?.Id)?.QuantityInBase ?? 1;
        var units = Math.Ceiling(LineSerials.Items.Count / size);
        if (!Numbers.TryParse(LineQuantity, out var now) || now < units || now == units + 1)
        {
            LineQuantity = units == 0 ? string.Empty : Numbers.Quantity(units);
        }
    }

    [RelayCommand]
    private void AddLine()
    {
        ErrorMessage = null;
        if (Picker.Product is not { } product || Picker.SelectedUnit is not { } unit)
        {
            ErrorMessage = "Scan or search for an item first.";
            return;
        }

        if (!Numbers.TryParse(LineQuantity, out var qty) || qty <= 0)
        {
            ErrorMessage = "Type a quantity more than zero.";
            return;
        }

        Lines.Add(Draft(product.Id, unit.Id, qty, product.Name, product.Sku, Picker.UnitCode(unit.Id), LineSerials.IsOn ? LineSerials.Texts : null));
        Picker.Clear();
        LineSerials.Close();
        LineQuantity = string.Empty;
    }

    [RelayCommand]
    private void RemoveLine(TransferDraftRow row) => Lines.Remove(row);

    private static TransferDraftRow Draft(Guid productId, Guid unitId, decimal qty, string name, string sku, string unitCode,
        IReadOnlyList<string>? serials = null) =>
        new(productId, unitId, qty, name, $"{sku} · {Numbers.Quantity(qty)} {unitCode}"
            + (serials is { Count: > 0 } ? "\nSN " + string.Join(", ", serials.Select(s => SerialItem.From(s).Display)) : string.Empty), serials);

    [RelayCommand]
    private Task SaveDraftAsync() => SaveAsync(send: false);

    [RelayCommand]
    private async Task SendAsync()
    {
        if (SelectedStore is not { } store)
        {
            ErrorMessage = "Choose the store to send to.";
            return;
        }

        if (Lines.Count == 0)
        {
            ErrorMessage = "Add at least one item.";
            return;
        }

        if (await navigator.ConfirmAsync("Send transfer",
                $"The goods leave this store's stock now and are on the way to {store.Title} until they count them. Send now?", "Send", "Not yet"))
        {
            await SaveAsync(send: true);
        }
    }

    private async Task SaveAsync(bool send)
    {
        if (SelectedStore is not { } store)
        {
            ErrorMessage = "Choose the store to send to.";
            return;
        }

        var command = new EditStockTransferCommand(TransferId, store.Id, Notes,
            Lines.Select(l => new TransferLineInput(l.ProductId, l.UnitId, l.Quantity, l.Serials)).ToList(), send);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<StockTransferHandler>().SaveAsync(command with { ApprovalId = approvalId }))
            is not { } saved)
        {
            return;
        }

        TransferId = saved.TransferId;
        if (saved.Number is not { } number)
        {
            Heading = "Transfer draft";
            Notify.Show(NoticeKind.Success, "Draft saved on this device.");
            return;
        }

        sync.Kick(); // so the other store sees it before the goods arrive
        await ShowAsync(saved.TransferId);
        Notify.Show(NoticeKind.Success, $"Sent as {number}.");
        await PrintSlipAsync();
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (TransferId is { } id && await navigator.ConfirmAsync("Delete draft", "Delete this draft?", "Delete", "Keep")
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<StockTransferHandler>().DeleteDraftAsync(new DeleteTransferDraftCommand(id, approvalId))))
        {
            await navigator.BackAsync();
        }
    }

    // ---- Counting in and settling ------------------------------------------------------------------------------------

    /// <summary>A scanned barcode adds one of that pack to its line.</summary>
    [RelayCommand]
    private async Task ScanAsync()
    {
        var code = ScanText.Trim();
        ScanText = string.Empty;
        if (code.Length == 0)
        {
            return;
        }

        if (Counts.FirstOrDefault(c => c.HasSerial(code)) is { } unitRow)
        {
            ErrorMessage = unitRow.Serials.Add(code) ? null : unitRow.Serials.Error;
            InfoMessage = HasError ? null : $"{unitRow.Title}: {unitRow.Counted} {unitRow.UnitCode}";
            return;
        }

        var hit = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();
            return await lookup.FindByBarcodeAsync(code) is { } found
                && (await lookup.GetDetailsAsync(found.ProductId))?.Units.FirstOrDefault(u => u.UnitId == found.UnitId) is { } unit
                    ? new Scanned(found.ProductId, unit.QuantityInBase, found.Name)
                    : null;
        });
        if (HasError)
        {
            return;
        }

        if (hit is null)
        {
            ErrorMessage = $"No item has the barcode {code}. Type the count on its line instead.";
            return;
        }

        var rows = Counts.Where(c => c.ProductId == hit.ProductId).ToList();
        if (rows.Count == 0)
        {
            ErrorMessage = $"{hit.Name} is not on this transfer. Set it aside and tell the sending store.";
            return;
        }

        // The same item can be on two lines (sacks and loose kilos): fill the first line that still has room.
        var row = rows.FirstOrDefault(r => r.TryRead(out var q) && q + hit.QuantityInBase <= r.Open) ?? rows[^1];
        row.Add(hit.QuantityInBase);
        InfoMessage = $"{row.Title}: {row.Counted} {row.UnitCode}";
    }

    [RelayCommand]
    private void AllArrived()
    {
        foreach (var row in Counts)
        {
            row.All();
        }
    }

    [RelayCommand]
    private async Task ReceiveAsync()
    {
        if (TransferId is not { } id || Read() is not { } counted)
        {
            return;
        }

        if (Counts.All(c => c.IsEmpty))
        {
            ErrorMessage = "Count what arrived first, or tap All arrived. If nothing arrived, type 0.";
            return;
        }

        var missingRows = Counts.Where(c => c.TryRead(out var q) && q < c.Open).ToList();
        var moreComing = false;
        if (missingRows.Count > 0)
        {
            const string later = "The rest is coming in another trip";
            const string missing = "That is all: the rest is missing or damaged";
            var answer = await navigator.ChooseAsync($"{missingRows.Count} item(s) are short. What about the rest?", [later, missing]);
            if (answer is null)
            {
                return;
            }

            moreComing = answer == later;
        }
        else if (!await navigator.ConfirmAsync("Receive", "Everything arrived. Add it to this store's stock?", "Receive", "Not yet"))
        {
            return;
        }

        var note = EntryNote;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<StockTransferHandler>()
                .ReceiveAsync(new ReceiveStockTransferCommand(id, counted, moreComing, note, approvalId))))
        {
            await DoneAsync(id, missingRows.Count == 0 ? "Received. Stock is updated."
                : moreComing ? "Stock is updated. The transfer stays open for the rest."
                : "Stock is updated. The sending store settles what is missing.");
        }
    }

    [RelayCommand]
    private Task PutBackAsync() => SettleAsync(putBack: true, "Put back", "The goods never left: add them back to this store's stock?", "Back in stock.");

    [RelayCommand]
    private Task RecordLossAsync() => SettleAsync(putBack: false, "Record loss", "Record these goods as lost or damaged on the way? This can't be changed afterwards.",
        "Loss recorded.");

    private async Task SettleAsync(bool putBack, string title, string question, string done)
    {
        if (TransferId is not { } id || Read() is not { } quantities || !await navigator.ConfirmAsync(title, question, title, "Cancel"))
        {
            return;
        }

        var note = EntryNote;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<StockTransferHandler>()
                .SettleAsync(new SettleStockTransferCommand(id, quantities, putBack, note, approvalId))))
        {
            await DoneAsync(id, done);
        }
    }

    [RelayCommand]
    private async Task ReverseReceiptAsync(TransferEntryRow row)
    {
        if (TransferId is { } id
            && await navigator.ConfirmAsync("Take receipt back", "This removes the goods of this receipt from the stock of this device. Continue?", "Take back", "Cancel")
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<StockTransferHandler>()
                .ReverseReceiptAsync(new ReverseTransferReceiptCommand(id, row.Id, approvalId))))
        {
            await DoneAsync(id, "Receipt taken back.");
        }
    }

    [RelayCommand]
    private async Task CancelTransferAsync()
    {
        if (TransferId is { } id
            && await navigator.ConfirmAsync("Cancel transfer", "The goods go back into this store's stock. Cancel this transfer?", "Cancel transfer", "Keep it")
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<StockTransferHandler>().CancelAsync(new CancelStockTransferCommand(id, approvalId))))
        {
            await DoneAsync(id, "Transfer cancelled. The goods are back in stock.");
        }
    }

    private async Task DoneAsync(Guid id, string message)
    {
        EntryNote = string.Empty;
        sync.Kick();
        await ShowAsync(id);
        Notify.Show(NoticeKind.Success, message);
    }

    /// <summary>The typed quantities, or null after showing which one can't be read.</summary>
    private List<TransferQuantityInput>? Read()
    {
        ErrorMessage = null;
        var list = new List<TransferQuantityInput>();
        foreach (var row in Counts)
        {
            if (!row.TryRead(out var quantity))
            {
                ErrorMessage = $"{row.Title}: type a number, 0 or more.";
                return null;
            }

            if (quantity > 0)
            {
                list.Add(new TransferQuantityInput(row.LineNumber, quantity,
                    row.Serials.Items.Count == 0 ? null : row.Serials.Texts));
            }
        }

        return list;
    }

    // ---- Slip --------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task PrintSlipAsync()
    {
        if (TransferId is not { } id)
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        if (await RunAsync((sp, _) => sp.GetRequiredService<StockTransferQueries>().SlipAsync(id, width)) is { } slip)
        {
            SlipText = DocumentOutput.Text(slip);
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: false);
        }
    }

    private sealed record Scanned(Guid ProductId, decimal QuantityInBase, string Name);
}
