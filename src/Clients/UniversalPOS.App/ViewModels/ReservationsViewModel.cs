using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>Reservations and pre-orders with their deposits.</summary>
public sealed partial class ReservationsViewModel(CommandRunner runner, INavigator navigator) : RecordListViewModel(runner, navigator, Routes.Reservation)
{
    protected override async Task<IReadOnlyList<RecordRow>?> ReadAsync(string? text, bool openOnly) =>
        (await RunAsync((sp, _) => sp.GetRequiredService<ReservationHandler>().ListAsync(text, openOnly)))?.Select(r => new RecordRow(r.Id,
            $"{r.CustomerName} · {r.Items}",
            string.Join(" · ", new[]
            {
                r.Number, r.IsPreOrder ? "pre-order" : null, r.Phone, r.Status switch
                {
                    ReservationStatus.PickedUp => "picked up",
                    ReservationStatus.Cancelled => "cancelled",
                    _ => $"deposit {Numbers.Money(r.Balance)}, to pay {Numbers.Money(r.ToPay)}",
                },
                (r.IsPreOrder ? "expected " : "pick up by ") + r.Date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture),
            }.Where(x => !string.IsNullOrEmpty(x))),
            r.Overdue ? "Past its day: call the customer" : null)).ToList();

    [RelayCommand]
    private Task NewAsync() => Navigator.GoToAsync(Routes.Reservation);

    [RelayCommand]
    private Task NewPreOrderAsync() => Navigator.GoToAsync(Routes.Reservation, new Dictionary<string, object> { [Routes.TypeParameter] = true });
}
