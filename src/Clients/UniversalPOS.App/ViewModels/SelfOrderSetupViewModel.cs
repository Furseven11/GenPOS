using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food.SelfOrdering;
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
    SelfOrderSignal signal) : PageViewModel(runner)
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
        Problem = IsOn ? server.Problem : null;
        AttackText = signal.LastAttack is { } attack
            ? $"A device on your Wi-Fi ({attack.Address}) tried to get in at {attack.At.ToLocalTime():h:mm tt} and was blocked. Nothing was taken from it. If you see this often, change your Wi-Fi password."
            : null;
        var addresses = SelfOrderServer.Addresses();
        AddressText = addresses.Count == 0 ? "Not connected to a network" : string.Join("  or  ", addresses.Take(3));
    }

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
