using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;

namespace UniversalPOS.App.ViewModels;

/// <summary>First run: "Start offline" (business, first store and owner created locally) or "Link to account".</summary>
public sealed partial class FirstRunViewModel(CommandRunner runner, INavigator navigator, IAppEnvironment environment)
    : PageViewModel(runner)
{
    [ObservableProperty]
    public partial string BusinessName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BusinessCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchName { get; set; } = "Main branch";

    [ObservableProperty]
    public partial string BranchCode { get; set; } = "MAIN";

    [ObservableProperty]
    public partial string OwnerName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OwnerUsername { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OwnerPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OwnerPinConfirm { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OwnerPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OwnerPasswordConfirm { get; set; } = string.Empty;

    [RelayCommand]
    private async Task StartOfflineAsync()
    {
        if (OwnerPin != OwnerPinConfirm)
        {
            ErrorMessage = "The two PINs are not the same.";
            return;
        }

        if (OwnerPassword != OwnerPasswordConfirm)
        {
            ErrorMessage = "The two passwords are not the same.";
            return;
        }

        var ok = await RunAsync(async (sp, _) =>
        {
            await sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
                BusinessCode: string.IsNullOrWhiteSpace(BusinessCode) ? DeriveCode(BusinessName) : BusinessCode,
                LegalName: BusinessName,
                TradeName: null,
                BranchCode: BranchCode,
                BranchName: BranchName,
                BranchAddress: null,
                DeviceName: environment.DeviceName,
                Platform: environment.Platform,
                AppVersion: environment.AppVersion,
                Owner: new FirstUserInput(OwnerUsername, OwnerName, OwnerPin, OwnerPassword)));
        });

        if (ok)
        {
            ClearSecrets();
            StoreModulesViewModel.AskOnce = true;
            await navigator.GoToAsync(Routes.SignIn);
        }
    }

    [RelayCommand]
    private Task LinkToAccountAsync() => navigator.GoToAsync(Routes.JoinAccount);

    [RelayCommand]
    private Task UseAsKioskAsync() => navigator.GoToAsync(Routes.KioskSetup);

    [RelayCommand]
    private Task RestoreFromFileAsync() => navigator.GoToAsync(Routes.Backup);

    private void ClearSecrets()
    {
        OwnerPin = OwnerPinConfirm = OwnerPassword = OwnerPasswordConfirm = string.Empty;
    }

    /// <summary>"Juan's Sari-Sari Store" → "JUANS-SARI-SARI-ST" (max 20).</summary>
    internal static string DeriveCode(string name)
    {
        var chars = name.ToUpperInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) ? c : c is ' ' or '-' ? '-' : '\0')
            .Where(c => c != '\0')
            .ToArray();
        var code = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return code.Length > 20 ? code[..20].TrimEnd('-') : code;
    }
}
