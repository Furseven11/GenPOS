using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Inventory;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// "Check the date" (docs/SPRINT-51.md): a barcode doesn't hold the date, so when an expired pack of the item may still be on the shelf, the cashier looks at
/// the pack. Asked once per item and sale. A look-up that fails never stops a sale.
/// </summary>
public sealed partial class TillViewModel
{
    private readonly HashSet<Guid> _datesChecked = [];
    private TaskCompletionSource<bool>? _dateAnswer;

    [ObservableProperty]
    public partial bool DateCheckOpen { get; set; }

    [ObservableProperty]
    public partial string DateCheckName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DateCheckText { get; set; } = string.Empty;

    private async Task AddAsync(Guid productId, Guid unitId)
    {
        if (await MayAddAsync(productId))
        {
            await AddCheckedAsync(productId, unitId);
        }
    }

    private async Task<bool> MayAddAsync(Guid productId)
    {
        if (DateCheckOpen)
        {
            return false; // scanned while the question is open: nothing may slip past it
        }

        if (_datesChecked.Contains(productId))
        {
            return true;
        }

        var service = SellingService;
        var found = await Runner.RunQuietlyAsync(sp => sp.GetRequiredService<ExpiryHandler>().CheckSaleAsync(productId, service));
        if (found is null)
        {
            return true;
        }

        if (DateCheckOpen)
        {
            return false;
        }

        ErrorMessage = null;
        DateCheckName = found.Name;
        DateCheckText = $"{Numbers.Quantity(found.Left)} {found.UnitCode} that expired on {ExpiryText.Date(found.ExpiredOn)} may still be on the shelf. "
                        + "Look at the date on this pack, and on every pack of it in this sale.";
        _dateAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        DateCheckOpen = true;
        var good = await _dateAnswer.Task;
        if (good)
        {
            _datesChecked.Add(productId);
        }

        return good;
    }

    [RelayCommand]
    private void DateIsGood() => AnswerDate(true);

    [RelayCommand]
    private void DateIsExpired()
    {
        var name = DateCheckName;
        AnswerDate(false);
        ErrorMessage = $"{name} was not added. Put the expired pack aside so that it can be taken out of stock.";
    }

    private void AnswerDate(bool good)
    {
        DateCheckOpen = false;
        _dateAnswer?.TrySetResult(good);
        _dateAnswer = null;
    }

    /// <summary>The next customer's packs are looked at again.</summary>
    private void ResetDates()
    {
        _datesChecked.Clear();
        AnswerDate(false);
    }
}
