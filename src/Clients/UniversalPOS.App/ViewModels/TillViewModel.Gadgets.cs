using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Computers and gadgets on the Sell till (docs/SPRINT-14.md): the serial of each unit, who sold it, the items of a
/// quotation, reservation or repair, the deposit at pick-up, and installments. Hidden while the module is off.
/// </summary>
public sealed partial class TillViewModel
{
    private const string Unassigned = "Nobody (the cashier only)";

    private Guid? _quotationId;
    private Guid? _reservationId;
    private Guid? _jobId;
    private Guid? _salespersonId;
    private bool _askSalesperson;
    private bool _serialsWired;

    /// <summary>The product whose units <see cref="EditSerials"/> lists.</summary>
    private Guid? _serialProduct;
    private int? _serialLine;
    private IReadOnlyList<SalespersonChoice> _salespeople = [];

    [ObservableProperty]
    public partial bool GadgetsOn { get; set; }

    /// <summary>"QTN-1-000012, prices hold until Jan 5".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAgreedText))]
    public partial string? AgreedText { get; set; }

    public bool HasAgreedText => AgreedText is not null;

    [ObservableProperty]
    public partial string SalespersonText { get; set; } = "Sold by…";

    /// <summary>Serials of the selected line.</summary>
    public SerialBox EditSerials { get; } = new();

    // ---- Installment entry ---------------------------------------------------------------------------------------------

    public ObservableCollection<string> Lenders { get; } = [];

    [ObservableProperty]
    public partial string? SelectedLender { get; set; }

    [ObservableProperty]
    public partial string InstallmentMonths { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApprovalCode { get; set; } = string.Empty;

    public bool IsInstallment => SelectedMethod?.Method.Code == PaymentMethodSetting.InstallmentCode;

    private async Task LoadGadgetsAsync()
    {
        if (!_serialsWired)
        {
            _serialsWired = true;
            EditSerials.Changed += (_, _) => _ = SerialsChangedAsync();
        }

        GadgetsOn = !_fastMode && !_foodMode && AppChrome.Current?.Modules.Gadgets == true;
        if (!GadgetsOn)
        {
            return;
        }

        var (loaded, _) = await Runner.RunAsync(async (sp, _) =>
        {
            var handler = sp.GetRequiredService<GadgetSettingsHandler>();
            return new TillGadgets(await handler.GetAsync(), await handler.SalespeopleAsync());
        });
        if (loaded is null)
        {
            return;
        }

        _askSalesperson = loaded.Settings.AskSalesperson;
        _salespeople = loaded.People;
        Lenders.Clear();
        foreach (var l in loaded.Settings.Lenders)
        {
            Lenders.Add(l);
        }
    }

    private void ResetGadgets()
    {
        _quotationId = _reservationId = _jobId = null;
        AgreedText = null;
        SetSalesperson(null);
        SelectedLender = null;
        InstallmentMonths = ApprovalCode = string.Empty;
        _serialLine = null;
        _serialProduct = null;
        EditSerials.Close();
    }

    private void RestoreGadgets(CartInput cart)
    {
        (_quotationId, _reservationId, _jobId) = (cart.QuotationId, cart.ReservationId, cart.JobOrderId);
        SetSalesperson(cart.SalespersonId);
    }

    // ---- Quotation, reservation or repair ------------------------------------------------------------------------------

    /// <summary>Puts the items of a quotation, reservation or repair on the empty cart at their agreed prices.</summary>
    public async Task OpenAgreedAsync(Guid? quotation, Guid? reservation, Guid? job)
    {
        if (_lines.Count > 0)
        {
            ErrorMessage = "Hold or clear the current cart first.";
            return;
        }

        var agreed = await RunAsync(async (sp, _) =>
        {
            if (quotation is { } q)
            {
                var handler = sp.GetRequiredService<QuotationHandler>();
                var view = await handler.GetAsync(q);
                return new AgreedCart(await handler.CartAsync(q), view.CustomerId, view.Row.CustomerName);
            }

            if (reservation is { } r)
            {
                var handler = sp.GetRequiredService<ReservationHandler>();
                return new AgreedCart(await handler.CartAsync(r), null, (await handler.GetAsync(r)).Row.CustomerName);
            }

            var jobs = sp.GetRequiredService<JobHandler>();
            return new AgreedCart(await jobs.CartAsync(job!.Value), null, (await jobs.GetAsync(job.Value)).Row.CustomerName);
        });
        if (agreed is null)
        {
            return;
        }

        (_quotationId, _reservationId, _jobId) = (quotation, reservation, job);
        CustomerName = agreed.CustomerName ?? string.Empty;
        if (agreed.CustomerId is { } customer)
        {
            _customerId = customer;
            CustomerInfo = $"{CustomerName} · tap Find to see the balance";
        }

        await ChangeAsync(lines =>
        {
            lines.AddRange(agreed.Lines);
            return null;
        });
        if (HasError)
        {
            var message = ErrorMessage;
            ResetCart();
            ErrorMessage = message;
        }
    }

    // ---- Serial numbers ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A code that is no barcode or SKU: the serial of a unit here (adds the unit), or an unknown one for the line that
    /// still needs a serial. False = not a serial, so it is used as a search.
    /// </summary>
    private async Task<bool> ScanSerialAsync(string code)
    {
        if (!GadgetsOn)
        {
            return false;
        }

        if (EditSerials.IsOn && EditSerials.AsksSecond)
        {
            EditSerials.Add(code);
            return true;
        }

        var (found, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<TillService>().ScanSerialAsync(code));
        if (found is { } unit)
        {
            await AddUnitAsync(unit.ProductId, unit.UnitId, unit.Serial);
            return true;
        }

        var missing = Lines.Where(l => l.HasMissing).ToList();
        var row = Selected is { HasMissing: true } ? Selected : missing.Count == 1 ? missing[0] : null;
        if (row is null)
        {
            return false;
        }

        // A product name typed in the scan box is a search, not a serial number.
        if (code.Trim().Contains(' ', StringComparison.Ordinal) || !code.Any(char.IsAsciiDigit))
        {
            return false;
        }

        if (row != Selected)
        {
            SelectLine(row);
        }

        if (!EditSerials.Add(code))
        {
            ErrorMessage = EditSerials.Error;
        }

        return true;
    }

    private async Task AddUnitAsync(Guid productId, Guid unitId, string serial)
    {
        if (_lines.Any(l => l.ProductId == productId && l.Serials?.Contains(serial, StringComparer.Ordinal) == true))
        {
            ErrorMessage = $"{SerialItem.From(serial).Display} is already on the cart.";
            return;
        }

        var open = Lines.Where(l => l.HasMissing && l.Line.ProductId == productId).Select(l => (int?)l.Index).FirstOrDefault();
        await ChangeAsync(lines =>
        {
            var i = open ?? lines.FindIndex(l => l.ProductId == productId && l.UnitId == unitId && l.OverridePrice is null && l.Discount == 0
                                                && l.AgreedLine is null && l.Note is null);
            if (i < 0)
            {
                lines.Add(new CartLineInput(productId, unitId, 1, Serials: [serial]));
                return lines.Count - 1;
            }

            var line = lines[i];
            lines[i] = line with { Quantity = open is null ? line.Quantity + 1 : line.Quantity, Amount = null, Serials = [.. line.Serials ?? [], serial] };
            return i;
        });
    }

    /// <summary>Shows the serials of the selected line. A half-scanned phone keeps waiting for its second IMEI.</summary>
    private void ShowSerials()
    {
        if (Selected is not { } row || row.Line.SerialKind == SerialTracking.None)
        {
            _serialLine = null;
            EditSerials.Close();
            return;
        }

        var serials = _lines[row.Index].Serials ?? [];
        var needed = (int)Math.Ceiling(row.Line.QuantityInBase);
        if (_serialLine == row.Index && _serialProduct == row.Line.ProductId && EditSerials.Texts.SequenceEqual(serials))
        {
            EditSerials.Needed = needed;
            return;
        }

        _serialLine = row.Index;
        _serialProduct = row.Line.ProductId;
        EditSerials.Open(row.Line.SerialKind, serials, needed: needed);
        _ = LoadChoicesAsync(row);
    }

    private async Task LoadChoicesAsync(CartLineRow row)
    {
        var (units, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().InStockAsync(row.Line.ProductId));
        if (_serialLine == row.Index && _serialProduct == row.Line.ProductId)
        {
            var mine = _lines.Where((_, i) => i != row.Index).SelectMany(l => l.Serials ?? []).ToHashSet(StringComparer.Ordinal);
            EditSerials.Offer((units ?? []).Where(u => !mine.Contains(u)).ToList());
        }
    }

    /// <summary>One more serial than units means one more unit.</summary>
    private Task SerialsChangedAsync()
    {
        if (Selected is not { } row || _serialLine != row.Index)
        {
            return Task.CompletedTask;
        }

        var index = row.Index;
        var size = row.Line.Quantity == 0 ? 1 : row.Line.QuantityInBase / row.Line.Quantity;
        var texts = EditSerials.Texts;
        return ChangeAsync(lines =>
        {
            var line = lines[index];
            lines[index] = line with
            {
                Serials = texts.Count == 0 ? null : texts,
                Quantity = texts.Count > line.Quantity * size ? Math.Ceiling(texts.Count / size) : line.Quantity,
            };
            return index;
        });
    }

    /// <summary>Fewer units: the last scanned serials go off the line.</summary>
    private IReadOnlyList<string>? Fit(int index, IReadOnlyList<string>? serials, decimal quantity)
    {
        if (serials is null || index >= Lines.Count || Lines[index].Line is not { Quantity: > 0 } line)
        {
            return serials;
        }

        var units = (int)Math.Ceiling(quantity * (line.QuantityInBase / line.Quantity));
        return serials.Count <= units ? serials : serials.Take(units).ToList();
    }

    /// <summary>Selects the first line that still needs serials instead of opening the payment.</summary>
    private bool MissingSerials(PricedCart priced)
    {
        if (priced.Lines.FirstOrDefault(l => l.SerialsMissing > 0) is not { } line)
        {
            return false;
        }

        if (Selected?.Index != line.Index)
        {
            SelectLine(Lines[line.Index]);
        }

        ErrorMessage = $"{line.Name}: scan {(line.SerialsMissing == 1 ? "the serial number" : $"{line.SerialsMissing} serial numbers")} before the payment.";
        return true;
    }

    // ---- Salesperson ---------------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task ChooseSalespersonAsync()
    {
        var names = _salespeople.Select(p => p.Name).Prepend(Unassigned).ToList();
        if (await _navigator.ChooseAsync("Who sold the items?", names) is not { } chosen)
        {
            return;
        }

        SetSalesperson(names.IndexOf(chosen) is > 0 and var i ? _salespeople[i - 1].Id : null);
        if (_lines.Count > 0)
        {
            await ChangeAsync(_ => Selected?.Index);
        }
    }

    private void SetSalesperson(Guid? id)
    {
        _salespersonId = id;
        SalespersonText = _salespeople.FirstOrDefault(p => p.Id == id) is { } p ? $"Sold by: {p.Name}" : "Sold by…";
    }

    private async Task<bool> SalespersonReadyAsync()
    {
        if (!GadgetsOn || !_askSalesperson || _salespersonId is not null)
        {
            return true;
        }

        await ChooseSalespersonAsync();
        if (_salespersonId is null && !HasError)
        {
            ErrorMessage = "Choose who sold the items before the payment.";
        }

        return _salespersonId is not null && !HasError;
    }

    // ---- Payment -------------------------------------------------------------------------------------------------------

    private void AddInstallmentMethod()
    {
        foreach (var m in Methods.Where(m => m.Method.Code == PaymentMethodSetting.InstallmentCode).ToList())
        {
            Methods.Remove(m);
        }

        if (GadgetsOn)
        {
            Methods.Add(new PaymentMethodRow(PaymentMethodSetting.Installment, false));
        }
    }

    /// <summary>At pick-up the whole deposit is used first; the customer pays the rest.</summary>
    private void AddDepositTender(PricedCart priced)
    {
        if (priced.DepositHeld > 0)
        {
            Tenders.Add(new TenderRow(1, PaymentMethodSetting.Deposit, priced.DepositHeld, null));
        }
    }

    private TenderRow? InstallmentTender(PaymentMethodSetting method, decimal amount)
    {
        if (SelectedLender is not { } lender)
        {
            ErrorMessage = "Choose the bank or lender.";
            return null;
        }

        if (!Numbers.TryParse(InstallmentMonths, out var months) || months != Math.Floor(months) || months is < 1 or > 120)
        {
            ErrorMessage = "Type the number of months.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(ApprovalCode))
        {
            ErrorMessage = "Type the lender's approval code.";
            return null;
        }

        return new TenderRow(Tenders.Count + 1, method, amount, null, new InstallmentInput(lender, (int)months, ApprovalCode.Trim()));
    }

    private sealed record TillGadgets(GadgetSettings Settings, IReadOnlyList<SalespersonChoice> People);

    private sealed record AgreedCart(IReadOnlyList<CartLineInput> Lines, Guid? CustomerId, string? CustomerName);
}
