using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.App.ViewModels;

/// <summary>One kind of selling with its switch.</summary>
public sealed partial class ModuleSwitch(string module, string icon, string title, string detail, bool isOn, string? locked) : ObservableObject
{
    public string Module { get; } = module;

    public string Icon { get; } = icon;

    public string Title { get; } = title;

    public string Detail { get; } = detail;

    /// <summary>Why it can't be switched on; null = the user's choice.</summary>
    public string? Locked { get; } = locked;

    public bool HasLock => Locked is not null;

    public bool CanSwitch => Locked is null || IsOn;

    [ObservableProperty]
    public partial bool IsOn { get; set; } = isOn;
}

/// <summary>"What does this store sell?" (docs/SPRINT-12.md §1): shows only the screens this store needs.</summary>
public sealed partial class StoreModulesViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private const string AskKey = "modules.ask";

    /// <summary>Set by a new business; Home opens this screen once, then never again by itself.</summary>
    public static bool AskOnce
    {
        get => Preferences.Default.Get(AskKey, false);
        set => Preferences.Default.Set(AskKey, value);
    }

    public ObservableCollection<ModuleSwitch> Modules { get; } = [];

    /// <summary>Some services are not in the plan: one line says how to add them.</summary>
    [ObservableProperty]
    public partial bool HasMore { get; set; }

    public async Task LoadAsync()
    {
        var view = await RunAsync((sp, _) => sp.GetRequiredService<StoreModulesHandler>().GetAsync());
        if (view is null)
        {
            return;
        }

        HasMore = view.HasMore;
        Modules.Clear();
        foreach (var r in view.Rows)
        {
            var (icon, title, detail) = r.Module switch
            {
                PlanFeatures.Store => (Icons.Sell, "Store: grocery, sari-sari, agrivet", "Scan items, sell by kilo or sack, wholesale prices."),
                PlanFeatures.Food => (Icons.Carinderia, "Carinderia and restaurant", "Serve first, pay later. Open orders, bills and split bills."),
                PlanFeatures.FastFood => (Icons.Drinks, "Fast food and café", "Pay first with a big order number. Sizes, meals and a ready list."),
                PlanFeatures.Gadgets => (Symbols.Smartphone, "Computers and gadgets", "Serial numbers, warranty, repairs, PC quotations, deposits and installments."),
                _ => (Icons.EWallet, "E-wallet, load and bills", "Cash-in, cash-out, load and bills payment."),
            };
            Modules.Add(new ModuleSwitch(r.Module, icon, title, detail, r.IsOn, r.Locked));
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        bool On(string module) => Modules.FirstOrDefault(m => m.Module == module)?.IsOn == true;
        var choice = new StoreModuleChoice(On(PlanFeatures.Store), On(PlanFeatures.Food), On(PlanFeatures.FastFood), On(PlanFeatures.EServices),
            On(PlanFeatures.Gadgets));
        if (!await RunAsync(async (sp, approvalId) =>
                await sp.GetRequiredService<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(choice, approvalId))))
        {
            return;
        }

        AskOnce = false;
        if (AppChrome.Current is { } chrome)
        {
            await chrome.RefreshModulesAsync();
        }

        Notify.Show(NoticeKind.Success, "The menu shows only what this branch sells. You can change it any time in App settings.", "Saved");
        await navigator.BackAsync();
    }
}
