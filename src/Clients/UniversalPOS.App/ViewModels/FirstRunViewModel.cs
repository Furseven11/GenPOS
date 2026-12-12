using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Organization;
using DomainPlatform = UniversalPOS.Domain.Devices.DevicePlatform;

namespace UniversalPOS.App.ViewModels;

/// <summary>First run: "Start offline" (create business locally) or "Link to account" (Phase 2).</summary>
public sealed partial class FirstRunViewModel(IServiceScopeFactory scopes) : ObservableObject
{
    [ObservableProperty]
    public partial string BusinessName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BusinessCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchName { get; set; } = "Main Store";

    [ObservableProperty]
    public partial string BranchCode { get; set; } = "MAIN";

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? InfoMessage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartOfflineCommand))]
    public partial bool IsBusy { get; set; }

    private bool CanStart() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartOfflineAsync()
    {
        ErrorMessage = null;
        InfoMessage = null;
        IsBusy = true;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<CreateLocalBusinessHandler>();
            await handler.HandleAsync(new CreateLocalBusinessCommand(
                BusinessCode: string.IsNullOrWhiteSpace(BusinessCode) ? DeriveCode(BusinessName) : BusinessCode,
                LegalName: BusinessName,
                TradeName: null,
                BranchCode: BranchCode,
                BranchName: BranchName,
                BranchAddress: null,
                DeviceName: DeviceInfo.Current.Name is { Length: > 0 } n ? n : DeviceInfo.Current.Model,
                Platform: DeviceInfo.Current.Platform == Microsoft.Maui.Devices.DevicePlatform.WinUI
                    ? DomainPlatform.Windows
                    : DomainPlatform.Android,
                AppVersion: AppInfo.Current.VersionString));

            await Shell.Current.GoToAsync(AppShell.HomeRoute);
        }
        catch (ValidationException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void LinkToAccount() =>
        InfoMessage = "Linking to a cloud account comes in a later version. Use \"Start offline\" for now; you can link later.";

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
