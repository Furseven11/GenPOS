using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.StoreOrders;

namespace UniversalPOS.App.ViewModels;

/// <summary>A held QR order that is being paid (docs/SPRINT-48.md). It stays held until the sale is complete.</summary>
public sealed partial class TillViewModel
{
    private Guid? _storeOrderId;

    /// <summary>"Order Q12 · Ana". On the screen only: the customer's name never goes on the sale.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStoreOrderTag))]
    public partial string? StoreOrderTag { get; set; }

    public bool HasStoreOrderTag => StoreOrderTag is not null;

    private void ForgetStoreOrder() => (_storeOrderId, StoreOrderTag) = (null, null);

    /// <summary>Puts a held order in the empty cart and goes straight to the payment.</summary>
    public async Task OpenStoreOrderAsync(Guid order)
    {
        if (_lines.Count > 0)
        {
            ErrorMessage = "Hold or clear the current cart first.";
            return;
        }

        var opened = await RunAsync((sp, _) => sp.GetRequiredService<StoreOrderDesk>().OpenInCartAsync(order));
        if (opened.Cart is null)
        {
            return;
        }

        (_storeOrderId, StoreOrderTag) = (order, opened.Title);
        await ChangeAsync(lines =>
        {
            lines.AddRange(opened.Cart.Lines);
            return null;
        });
        if (HasError)
        {
            var message = ErrorMessage;
            ResetCart();
            ErrorMessage = message;
            return;
        }

        if (Priced is { } priced && priced.Total != opened.Total)
        {
            Notify.Show(NoticeKind.Warning, $"It was {Numbers.Money(opened.Total)} when it was ordered and is {Numbers.Money(priced.Total)} now. Tell the customer.", "The price changed");
        }

        await PayAsync();
    }
}
