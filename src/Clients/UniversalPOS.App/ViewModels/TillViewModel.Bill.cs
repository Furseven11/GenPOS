using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item of an open order in the split-bill panel: how many go on the next bill.</summary>
public sealed partial class SplitRow(int index, string name, decimal remaining, string? addOns) : ObservableObject
{
    public int Index { get; } = index;

    public string Name { get; } = name;

    public decimal Remaining { get; } = remaining;

    /// <summary>"+ Plain rice" etc.: add-ons go on the same bill in the same share.</summary>
    public string? AddOns { get; } = addOns;

    public bool HasAddOns => AddOns is not null;

    public string RemainingText => $"{Numbers.Quantity(Remaining)} left";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnBillText), nameof(IsOnBill))]
    public partial decimal OnBill { get; set; }

    public string OnBillText => Numbers.Quantity(OnBill);

    public bool IsOnBill => OnBill > 0;
}

/// <summary>
/// Bill-out on the till (Sprint 08e Step 3): print the bill of an open order, split it into several bills (each its own
/// sale and number), SC/PWD for a group (several beneficiaries, pro-rata by diners or by ticking what each one ate), a
/// cash tip at payment, and a helper that shows each person's share when the bill is paid in equal parts.
/// </summary>
public sealed partial class TillViewModel
{
    private List<CartLineInput>? _splitLines;
    private PricedCart? _splitPriced;
    private Guid? _resumeOrderId;
    private SpecialDiscountRule? _specialRule;

    public ObservableCollection<SplitRow> SplitRows { get; } = [];

    public bool ShowSplit => Panel == TillPanel.Split;

    [ObservableProperty]
    public partial string SplitTotalText { get; set; } = string.Empty;

    /// <summary>Cash tips are switched on in the food settings.</summary>
    public bool TipsOn => FoodEnabled && _food.Tips;

    [ObservableProperty]
    public partial string TipText { get; set; } = string.Empty;

    /// <summary>"Each of 3 pays ₱58.34 (last ₱58.32)" after Split equally.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShare))]
    public partial string? ShareText { get; set; }

    public bool HasShare => ShareText is not null;

    [ObservableProperty]
    public partial string NextBillText { get; set; } = "New sale";

    /// <summary>SC/PWD on a group bill: more beneficiaries can be added.</summary>
    public bool CanAddBeneficiary => _special is { Split: not GroupSplit.None };

    /// <summary>SC/PWD by picked items: the selected line can be ticked for a beneficiary.</summary>
    public bool CanPickForSpecial => _special is { Split: GroupSplit.PickItems } && Selected is { } row && row.Index < _lines.Count;

    /// <summary>The amount the payment panel collects: the split bill, or the whole cart.</summary>
    private decimal PayTotal => (_splitPriced ?? Priced)?.Total ?? 0m;

    private void ResetBill()
    {
        _splitLines = null;
        _splitPriced = null;
        _specialRule = null;
        TipText = string.Empty;
        ShareText = null;
        SplitRows.Clear();
        OnSpecialChanged();
    }

    private void OnSpecialChanged()
    {
        OnPropertyChanged(nameof(HasSpecial));
        OnPropertyChanged(nameof(NoSpecial));
        OnPropertyChanged(nameof(CanAddBeneficiary));
        OnPropertyChanged(nameof(CanPickForSpecial));
    }

    partial void OnSelectedChanged(CartLineRow? value) => OnPropertyChanged(nameof(CanPickForSpecial));

    private decimal Tip() =>
        string.IsNullOrWhiteSpace(TipText) ? 0m : Numbers.TryParse(TipText, out var tip) && tip >= 0 ? decimal.Round(tip, 2) : -1m;

    /// <summary>The line's kitchen state and its SC/PWD ticks, under the line.</summary>
    private string? LineNote(int index)
    {
        var kitchen = KitchenText(index);
        if (index >= _lines.Count || _lines[index].Picks is not { Count: > 0 } picks || _special is null)
        {
            return kitchen;
        }

        var people = _special.People;
        var ticks = string.Join(", ", picks.Select(p =>
            $"{(p.Beneficiary < people.Count ? people[p.Beneficiary].Name : "?")} × {Numbers.Quantity(p.Quantity)}"));
        return kitchen is null ? $"{_special.TypeCode}: {ticks}" : $"{kitchen} · {_special.TypeCode}: {ticks}";
    }

    private string SpecialSummary(PricedCart priced)
    {
        var s = _special!;
        var text = priced.SpecialNote ?? $"{s.TypeCode} · {s.Name}";
        return s.Split switch
        {
            GroupSplit.ProRata => $"{s.TypeCode} group: {s.People.Count} of {s.Diners} diners (pro-rata) · {string.Join(", ", s.People.Select(p => p.Name))}",
            GroupSplit.PickItems => $"{s.TypeCode} group, ticked items: {string.Join(", ", s.People.Select(p => p.Name))}",
            _ => text,
        };
    }

    // ---- SC/PWD for groups ----
    /// <summary>Asks how the SC/PWD discount applies on a food bill; null when cancelled.</summary>
    private async Task<(GroupSplit Split, int Diners)?> AskGroupSplitAsync()
    {
        if (CurrentOrderType is OrderType.TakeOut or OrderType.Delivery)
        {
            // Take-out and delivery: only the beneficiary's own single meal (ticked).
            return (GroupSplit.PickItems, 0);
        }

        const string alone = "Eating alone: the whole bill";
        const string proRata = "Group: share by number of diners (pro-rata)";
        const string pick = "Group: tick what each one ate";
        var options = _food.DefaultGroupSplit == GroupSplit.PickItems ? new[] { pick, proRata, alone } : [proRata, pick, alone];
        var choice = await _navigator.ChooseAsync("Who shares this bill?", options);
        switch (choice)
        {
            case alone:
                return (GroupSplit.None, 0);
            case pick:
                return (GroupSplit.PickItems, 0);
            case proRata:
                var suggested = _order?.GuestCount > 0 ? $" (order says {_order.GuestCount})" : string.Empty;
                var text = await _navigator.PromptAsync("Pro-rata", $"How many people ate, SC/PWD included?{suggested}", "OK", 3);
                if (string.IsNullOrWhiteSpace(text) && _order?.GuestCount > 0)
                {
                    return (GroupSplit.ProRata, _order.GuestCount);
                }

                if (!int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var diners) || diners < 1)
                {
                    ErrorMessage = "Enter the number of diners.";
                    return null;
                }

                return (GroupSplit.ProRata, diners);
            default:
                return null;
        }
    }

    /// <summary>Adds another senior or PWD to a group bill (same discount type).</summary>
    [RelayCommand]
    private async Task AddBeneficiaryAsync()
    {
        if (_special is not { Split: not GroupSplit.None } current || _specialRule is null)
        {
            return;
        }

        var person = await AskPersonAsync(_specialRule);
        if (person is null)
        {
            return;
        }

        var updated = current with { Others = [.. current.Others ?? [], person] };
        if (updated.Split == GroupSplit.ProRata && updated.Diners < updated.People.Count)
        {
            updated = updated with { Diners = updated.People.Count };
        }

        _special = updated;
        OnSpecialChanged();
        await ChangeAsync(_ => Selected?.Index);
        if (HasError)
        {
            _special = current;
            OnSpecialChanged();
            await ChangeAsync(_ => Selected?.Index);
        }
    }

    /// <summary>Ticks (or unticks) the selected item for one beneficiary of a pick-items group bill.</summary>
    [RelayCommand]
    private async Task PickForSpecialAsync()
    {
        if (_special is not { Split: GroupSplit.PickItems } special || Selected is not { } row || row.Index >= _lines.Count)
        {
            return;
        }

        var index = row.Index;
        var people = special.People;
        var who = 0;
        if (people.Count > 1)
        {
            var names = people.Select((p, i) => $"{i + 1}. {p.Name}").ToList();
            var pick = await _navigator.ChooseAsync($"Who ate {row.Line.Name}?", names);
            if (pick is null)
            {
                return;
            }

            who = names.IndexOf(pick);
        }

        var picks = (_lines[index].Picks ?? []).ToList();
        var existing = picks.FindIndex(p => p.Beneficiary == who);
        if (existing >= 0)
        {
            picks.RemoveAt(existing);
        }
        else
        {
            var qty = 1m;
            var left = row.Line.Quantity - picks.Sum(p => p.Quantity);
            if (left <= 0)
            {
                ErrorMessage = $"All of {row.Line.Name} is already ticked.";
                return;
            }

            if (left > 1)
            {
                var text = await _navigator.PromptAsync(row.Line.Name, $"How many did {people[who].Name} eat? (1 to {Numbers.Quantity(left)})", "OK", 6);
                if (text is null)
                {
                    return;
                }

                if (!Numbers.TryParse(text, out qty) || qty <= 0 || qty > left)
                {
                    ErrorMessage = $"Enter 1 to {Numbers.Quantity(left)}.";
                    return;
                }
            }
            else
            {
                qty = left;
            }

            picks.Add(new SpecialPick(who, qty));
        }

        await ChangeAsync(lines =>
        {
            lines[index] = lines[index] with { Picks = picks.Count == 0 ? null : picks };
            for (var i = 0; _fastMode && i < lines.Count; i++)
            {
                if (lines[i].AddOnOf == index)
                {
                    lines[i] = lines[i] with { Picks = lines[index].Picks }; // a fast order shows a meal as one item, so the tick covers all of it
                }
            }

            return index;
        });
    }

    // ---- Bill ----
    /// <summary>Saves the order, then prints its bill (BILL, then BILL REPRINT); shown on screen when no printer answers.</summary>
    [RelayCommand]
    private async Task PrintBillAsync()
    {
        var saved = await SaveOrderCoreAsync();
        if (saved is null)
        {
            return;
        }

        var picks = _lines.Where(l => l.OrderLineId is not null && l.Picks is { Count: > 0 })
            .ToDictionary(l => l.OrderLineId!.Value, l => l.Picks!);
        var special = _special;
        var width = _printerSettings.Get().PaperWidth;
        var result = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>()
            .PrintBillAsync(new PrintBillCommand(saved.Id, special, picks.Count == 0 ? null : picks), width));
        if (result is null)
        {
            return;
        }

        await LoadOrderAsync(result.Order);
        var text = string.Join('\n', ReceiptBuilder.ToText(result.Document));
        try
        {
            if (_printerSettings.Get().CanPrint)
            {
                await _printer.PrintReceiptAsync(result.Document);
                Notify.Show(NoticeKind.Success, $"Amount due {Numbers.Money(result.Total)}.", result.Prints > 1 ? "Bill reprinted" : "Bill printed");
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Bill printing failed");
            ErrorMessage = "The printer did not respond. The bill is on screen.";
        }

        TicketTitle = result.Prints > 1 ? "Bill (reprint)" : "Bill";
        TicketNote = "No receipt printer is set up on this device, or it did not respond, so the bill is shown here.";
        TicketText = text;
        Panel = TillPanel.Ticket;
    }

    // ---- Split bill ----
    /// <summary>Saves the order and shows its items, to choose what goes on the next bill.</summary>
    [RelayCommand]
    private async Task ShowSplitAsync()
    {
        if (_order is null)
        {
            ErrorMessage = "Save the order first; a split bill pays part of an open order.";
            return;
        }

        if (await SaveOrderCoreAsync() is null)
        {
            return;
        }

        SplitRows.Clear();
        for (var i = 0; i < _lines.Count; i++)
        {
            if (_lines[i].AddOnOf is not null || i >= Lines.Count)
            {
                continue;
            }

            var addOns = Lines.Where(r => r.Line.AddOnOf == i).Select(r => "+ " + r.Line.Name).ToList();
            SplitRows.Add(new SplitRow(i, Lines[i].Line.Name, _lines[i].Quantity, addOns.Count == 0 ? null : string.Join(", ", addOns)));
        }

        SplitTotalText = "Tap + on the items of this bill.";
        Panel = TillPanel.Split;
    }

    [RelayCommand]
    private void SplitAdd(SplitRow? row)
    {
        if (row is not null && row.OnBill < row.Remaining)
        {
            row.OnBill = Math.Min(row.Remaining, row.OnBill + 1);
            SplitTotalText = $"{SplitRows.Count(r => r.IsOnBill)} item(s) on this bill";
        }
    }

    [RelayCommand]
    private void SplitRemove(SplitRow? row)
    {
        if (row is not null && row.OnBill > 0)
        {
            row.OnBill = Math.Max(0, row.OnBill - 1);
            SplitTotalText = $"{SplitRows.Count(r => r.IsOnBill)} item(s) on this bill";
        }
    }

    [RelayCommand]
    private void SplitAll(SplitRow? row)
    {
        if (row is not null)
        {
            row.OnBill = row.Remaining;
            SplitTotalText = $"{SplitRows.Count(r => r.IsOnBill)} item(s) on this bill";
        }
    }

    /// <summary>Prices the chosen items (add-ons follow their item in the same share) and opens the payment panel for them.</summary>
    [RelayCommand]
    private async Task PaySplitAsync()
    {
        var chosen = SplitRows.Where(r => r.IsOnBill).ToList();
        if (chosen.Count == 0)
        {
            ErrorMessage = "Tap + on at least one item.";
            return;
        }

        var lines = new List<CartLineInput>();
        foreach (var r in chosen)
        {
            var item = _lines[r.Index];
            var full = r.OnBill == item.Quantity;
            var newIndex = lines.Count;
            lines.Add(Part(item, r.OnBill, full));
            for (var j = r.Index + 1; j < _lines.Count; j++)
            {
                if (_lines[j].AddOnOf == r.Index)
                {
                    var addOn = _lines[j];
                    var qty = full ? addOn.Quantity : decimal.Round(addOn.Quantity * r.OnBill / item.Quantity, 3);
                    lines.Add(Part(addOn, qty, full) with { AddOnOf = newIndex });
                }
            }
        }

        var cart = BuildCart(lines);
        if (cart is null)
        {
            return;
        }

        var priced = await RunAsync((sp, _) => sp.GetRequiredService<TillService>().PriceAsync(cart));
        if (priced is null)
        {
            return;
        }

        _splitLines = lines;
        _splitPriced = priced;
        await OpenPaymentAsync(priced);

        static CartLineInput Part(CartLineInput line, decimal qty, bool full) =>
            line with
            {
                Quantity = qty,
                Amount = full ? line.Amount : null,
                Picks = full || line.Picks is null || line.Picks.Sum(p => p.Quantity) <= qty ? line.Picks : null,
            };
    }

    /// <summary>True when the split bill takes every item of the order in full (it then closes the order).</summary>
    private bool SplitPaysAll() =>
        _splitLines is { } split && split.Count == _lines.Count
        && split.All(s => _lines.Any(l => l.OrderLineId == s.OrderLineId && l.Quantity == s.Quantity));

    // ---- Payment helpers ----
    /// <summary>Paying in equal parts: shows each person's share and puts it in the amount box.</summary>
    [RelayCommand]
    private async Task SplitEquallyAsync()
    {
        var text = await _navigator.PromptAsync("Split equally", "How many people pay?", "OK", 3);
        if (text is null)
        {
            return;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var people) || people is < 2 or > 50)
        {
            ErrorMessage = "Enter 2 to 50 people.";
            return;
        }

        var due = Math.Max(0, Remaining(includeEntry: false));
        var share = Math.Ceiling(due * 100m / people) / 100m;
        var last = Math.Max(0, due - (share * (people - 1)));
        ShareText = last == share
            ? $"Each of {people} pays {Numbers.Money(share)}. Add each payment with Add payment."
            : $"Each of {people} pays {Numbers.Money(share)} (the last {Numbers.Money(last)}). Add each payment with Add payment.";
        PayAmount = share.ToString("0.00", CultureInfo.CurrentCulture);
    }
}
