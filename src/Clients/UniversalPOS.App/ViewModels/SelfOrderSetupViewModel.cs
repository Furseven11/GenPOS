using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Infrastructure.Cloud;
using UniversalPOS.Infrastructure.SelfOrdering;

namespace UniversalPOS.App.ViewModels;

public sealed record PairedKioskRow(PairedKiosk Kiosk)
{
    public string Name => Kiosk.Name;

    public string Detail => $"Added {Kiosk.PairedAt.ToLocalTime():MMM d, yyyy h:mm tt}";
}

public sealed record TimeLimitChoice(int Minutes)
{
    public string Text => Minutes == 60 ? "1 hour" : Minutes == 120 ? "2 hours" : $"{Minutes} minutes";
}

/// <summary>Self-ordering on the till (docs/SPRINT-19.md §4): on or off, this till's address, and its kiosks.</summary>
public sealed partial class SelfOrderSetupViewModel(CommandRunner runner, INavigator navigator, IUiDispatcher dispatcher, SelfOrderServer server,
    SelfOrderSignal signal, SelfOrderServerOptions options, IPrinterSettingsStore printerSettings, IReceiptPrinterService printer, IFileExchange files,
    ILogger<SelfOrderSetupViewModel> logger) : PageViewModel(runner)
{
    private bool _filling;

    public ObservableCollection<PairedKioskRow> Kiosks { get; } = [];

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial bool NoKiosks { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; set; }

    public bool HasProblem => Problem is not null;

    /// <summary>Kiosks or phones: what both need shows then.</summary>
    [ObservableProperty]
    public partial bool IsAnyOn { get; set; }

    // ---- The menu on customers' phones ----
    private OrderPoster? _poster;
    private string? _posterAddress;
    private (string Name, string Password) _savedWifi = (string.Empty, string.Empty);

    [ObservableProperty]
    public partial bool PhonesOn { get; set; }

    /// <summary>The menu opens through the server, with any internet.</summary>
    [ObservableProperty]
    public partial bool OnlineOn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOnlineProblem))]
    public partial string? OnlineProblem { get; set; }

    public bool HasOnlineProblem => OnlineProblem is not null;

    [ObservableProperty]
    public partial string WifiName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WifiPassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMenuQr))]
    public partial ImageSource? MenuQr { get; set; }

    public bool HasMenuQr => MenuQr is not null;

    [ObservableProperty]
    public partial string MenuLink { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddressWarning))]
    public partial string? AddressWarning { get; set; }

    public bool HasAddressWarning => AddressWarning is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPhoneInfo))]
    public partial string? PhoneInfo { get; set; }

    public bool HasPhoneInfo => PhoneInfo is not null;

    /// <summary>A device in the store's network was blocked since the app started.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttack))]
    public partial string? AttackText { get; set; }

    public bool HasAttack => AttackText is not null;

    public IReadOnlyList<TimeLimitChoice> TimeLimits { get; } = [.. new[] { 5, 10, 15, 30, 45, 60, 120 }.Select(m => new TimeLimitChoice(m))];

    [ObservableProperty]
    public partial TimeLimitChoice? TimeLimit { get; set; }

    [ObservableProperty]
    public partial string AddressText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCode))]
    public partial string? CodeText { get; set; }

    public bool HasCode => CodeText is not null;

    [ObservableProperty]
    public partial string CodeNote { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        Unload();
        signal.SettingsChanged += OnChanged;
        signal.Attacked += OnChanged;
        server.StateChanged += OnChanged;
        await FillAsync();
    }

    public void Unload()
    {
        signal.SettingsChanged -= OnChanged;
        signal.Attacked -= OnChanged;
        server.StateChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => dispatcher.Post(() => _ = FillAsync());

    private async Task FillAsync()
    {
        var (settings, error) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SelfOrderDesk>().GetSettingsAsync());
        if (settings is null)
        {
            ErrorMessage = error;
            return;
        }

        _filling = true;
        IsOn = settings.Enabled;
        PhonesOn = settings.PhonesEnabled;
        OnlineOn = settings.Phones is { Online: true };
        OnlineProblem = server.OnlineProblem;
        IsAnyOn = settings.AnyEnabled;
        TimeLimit = TimeLimits.FirstOrDefault(t => t.Minutes == settings.UnpaidMinutes);
        _filling = false;
        if (settings.Kiosks.Count > Kiosks.Count)
        {
            CodeText = null; // the code was used
        }

        Kiosks.Clear();
        foreach (var k in settings.Kiosks)
        {
            Kiosks.Add(new PairedKioskRow(k));
        }

        NoKiosks = Kiosks.Count == 0;
        Problem = IsAnyOn ? server.Problem : null;
        AttackText = signal.LastAttack is { } attack
            ? $"A device on your Wi-Fi ({attack.Address}) tried to get in at {attack.At.ToLocalTime():h:mm tt} and was blocked. Nothing was taken from it. If you see this often, change your Wi-Fi password."
            : null;
        var addresses = SelfOrderServer.Addresses();
        AddressText = addresses.Count == 0 ? "Not connected to a network" : string.Join("  or  ", addresses.Take(3));
        await FillPhonesAsync(settings.Phones, addresses);
    }

    private async Task FillPhonesAsync(PhoneMenuSettings? phones, IReadOnlyList<string> addresses)
    {
        var wifi = (phones?.WifiName ?? string.Empty, phones?.WifiPassword ?? string.Empty);
        if (wifi != _savedWifi)
        {
            (WifiName, WifiPassword) = _savedWifi = wifi; // not while someone types and something else changes
        }

        AddressWarning = null;
        if (phones is { Enabled: true, Online: true })
        {
            var (made, _) = await Runner.RunAsync(async (sp, _) =>
                await sp.GetRequiredService<IDeviceCredentialVault>().GetAsync() is { } device
                && sp.GetRequiredService<CloudPhoneMenuClient>().LinkFor(device.DeviceId, phones.Token) is { } link
                    ? OrderPoster.ForInternet(await sp.GetRequiredService<SelfOrderDesk>().StoreNameAsync(), link) : null);
            _posterAddress = phones.Address; // the link does not hold it
            ShowPoster(made, "Link this device to a cloud account first (Settings, Cloud account).");
            return;
        }

        if (phones is not { Enabled: true } || addresses.Count == 0)
        {
            ShowPoster(null, phones is { Enabled: true } ? "Connect this counter to the store's Wi-Fi or network first." : string.Empty);
            return;
        }

        // The printed address stays as long as the till still has it; a second network card must not change the code.
        _posterAddress = phones.Address is { } printed && addresses.Contains(printed) ? printed : addresses[0];
        if (phones.Address is not null && phones.Address != _posterAddress)
        {
            AddressWarning = $"This counter's address changed from {phones.Address} to {_posterAddress}. The QR code you printed does not work now. Print it again, and ask whoever set up your router to keep the address the same.";
        }

        var (store, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SelfOrderDesk>().StoreNameAsync());
        ShowPoster(OrderPoster.For(store ?? "Our store", _posterAddress, options.Port, phones), string.Empty);
    }

    private void ShowPoster(OrderPoster? poster, string whyNot)
    {
        var picture = poster is null ? null : BarcodeImages.QrPng(poster.MenuLink);
        (_poster, MenuLink) = (poster, poster?.MenuLink ?? whyNot);
        MenuQr = picture is null ? null : ImageSource.FromStream(() => new MemoryStream(picture));
    }

    partial void OnOnlineOnChanged(bool value)
    {
        if (!_filling)
        {
            _ = SwitchOnlineAsync(value);
        }
    }

    private async Task SwitchOnlineAsync(bool on)
    {
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().SetPhonesOnlineAsync(on, approvalId)))
        {
            PhoneInfo = "The QR code changed. Print it again.";
            return;
        }

        var problem = ErrorMessage;
        await FillAsync();
        ErrorMessage = problem;
    }

    partial void OnPhonesOnChanged(bool value)
    {
        if (!_filling)
        {
            _ = SwitchPhonesAsync(value);
        }
    }

    private async Task SwitchPhonesAsync(bool on)
    {
        PhoneInfo = null;
        if (!await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().SetPhonesEnabledAsync(on, approvalId)))
        {
            var problem = ErrorMessage;
            await FillAsync();
            ErrorMessage = problem;
        }
    }

    [RelayCommand]
    private async Task SaveWifiAsync()
    {
        var (name, password) = (WifiName, WifiPassword);
        PhoneInfo = await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().SavePhoneWifiAsync(name, password, approvalId))
            ? "Wi-Fi saved. Print the QR code again." : null;
    }

    [RelayCommand]
    private async Task NewQrAsync()
    {
        if (await navigator.ConfirmAsync("Make a new QR code", "The QR codes you printed stop working at once. You have to print the new one.", "Make a new one", "Cancel"))
        {
            PhoneInfo = await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().NewPhoneCodeAsync(approvalId)) ? "New QR code made. Print it now." : null;
        }
    }

    [RelayCommand]
    private async Task PrintQrAsync()
    {
        if (_poster is not { } poster)
        {
            return;
        }

        ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, poster.ToReceipt(printerSettings.Get().PaperWidth), openDrawer: false);
        PhoneInfo = null;
        if (ErrorMessage is null && await RememberAddressAsync())
        {
            PhoneInfo = "Sent to the printer.";
        }
    }

    [RelayCommand]
    private async Task SavePosterAsync()
    {
        if (_poster is not { } poster)
        {
            return;
        }

        PhoneInfo = null;
        var saved = await RunAsync((_, _) => files.SaveTextFileAsync("Order-on-your-phone.html", poster.ToHtml(text => BarcodeImages.QrPng(text, 720))));
        if (saved is not null && await RememberAddressAsync())
        {
            PhoneInfo = $"Saved as {saved}. Open it in a browser and print it on A4.";
        }
    }

    private Task<bool> RememberAddressAsync() => _posterAddress is null || _poster is { Online: true } ? Task.FromResult(true)
        : RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().RememberPhoneAddressAsync(_posterAddress, approvalId));

    partial void OnIsOnChanged(bool value)
    {
        if (!_filling)
        {
            _ = SwitchAsync(value);
        }
    }

    partial void OnTimeLimitChanged(TimeLimitChoice? value)
    {
        if (!_filling && value is not null)
        {
            _ = SaveTimeLimitAsync(value.Minutes);
        }
    }

    private async Task SaveTimeLimitAsync(int minutes)
    {
        if (!await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().SetUnpaidMinutesAsync(minutes, approvalId)))
        {
            var problem = ErrorMessage;
            await FillAsync();
            ErrorMessage = problem;
        }
    }

    private async Task SwitchAsync(bool on)
    {
        CodeText = null;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().SetEnabledAsync(on, approvalId)))
        {
            return; // the change comes back through OnChanged
        }

        var problem = ErrorMessage;
        await FillAsync();
        ErrorMessage = problem;
    }

    [RelayCommand]
    private async Task AddKioskAsync()
    {
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().NewPairingCodeAsync(approvalId)) is { } code)
        {
            CodeText = code.Code;
            CodeNote = $"For one kiosk, until {code.ExpiresAt.ToLocalTime():h:mm tt}.";
        }
    }

    [RelayCommand]
    private async Task RemoveKioskAsync(PairedKioskRow? row)
    {
        if (row is not null && await navigator.ConfirmAsync($"Remove {row.Name}", "This kiosk can't send orders any more until you add it again.", "Remove", "Cancel"))
        {
            await RunAsync((sp, approvalId) => sp.GetRequiredService<SelfOrderDesk>().RemoveKioskAsync(row.Kiosk.Id, approvalId));
        }
    }

    [RelayCommand]
    private Task UseThisDeviceAsync() => navigator.GoToAsync(Routes.KioskSetup);
}
