using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Licensing;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

public sealed record GadgetTile(string Icon, string Title, string Detail, string Route);

/// <summary>The Computers and gadgets menu item: every screen of the module in one place, with what is open now.</summary>
public sealed partial class GadgetsViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    public ObservableCollection<GadgetTile> Tiles { get; } = [];

    [ObservableProperty]
    public partial bool IsOff { get; set; }

    public async Task LoadAsync()
    {
        var open = await RunAsync(async (sp, _) => new Counts(
            (await sp.GetRequiredService<StoreModulesHandler>().ActiveAsync()).Gadgets,
            await sp.GetRequiredService<JobHandler>().ListAsync(),
            await sp.GetRequiredService<ReservationHandler>().ListAsync(),
            (await sp.GetRequiredService<QuotationHandler>().ListAsync(packages: false)).Count));
        if (open is null)
        {
            return;
        }

        IsOff = !open.IsOn;
        var late = open.Jobs.Count(j => j.Late);
        var overdue = open.Reservations.Count(r => r.Overdue);
        Tiles.Clear();
        Tiles.Add(new GadgetTile(Icons.BarcodeScanner, "Serial numbers", "Look up a unit: supplier, sale, warranty and claims.", Routes.Serials));
        Tiles.Add(new GadgetTile(Icons.VerifiedUser, "Claims and repairs", open.Jobs.Count == 0 ? "Warranty claims and paid repairs."
            : $"{open.Jobs.Count} open" + (late > 0 ? $" · {late} past 30 days" : string.Empty), Routes.Jobs));
        Tiles.Add(new GadgetTile(Icons.Description, "Quotations and PC builds", open.Quotations == 0 ? "PC builds by part, packages and printed quotations."
            : $"{open.Quotations} open", Routes.Quotations));
        Tiles.Add(new GadgetTile(Icons.CalendarMonth, "Reservations and pre-orders", open.Reservations.Count == 0 ? "Deposits and items set aside."
            : $"{open.Reservations.Count} open · deposits {Numbers.Money(open.Reservations.Sum(r => r.Balance))}"
              + (overdue > 0 ? $" · {overdue} past the pick-up day" : string.Empty), Routes.Reservations));
        if (session.Current?.Has(Permissions.InstallmentsManage) == true)
        {
            Tiles.Add(new GadgetTile(Icons.AccountBalance, "Installments", "What banks and lenders still owe the store.", Routes.Installments));
        }

        if (session.Current?.Has(Permissions.BusinessEdit) == true)
        {
            Tiles.Add(new GadgetTile(Icons.Settings, "Setup", "Lenders, PC parts, days, the deposit rule and salespeople.", Routes.GadgetSettings));
        }
    }

    [RelayCommand]
    private Task OpenAsync(GadgetTile tile) => navigator.GoToAsync(tile.Route);

    [RelayCommand]
    private Task ModulesAsync() => navigator.GoToAsync(Routes.StoreModules);

    private sealed record Counts(bool IsOn, IReadOnlyList<JobRow> Jobs, IReadOnlyList<ReservationRow> Reservations, int Quotations);
}
