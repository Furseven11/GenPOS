using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>A manager enters their username and PIN on this screen to approve one action.</summary>
public sealed partial class ApprovalViewModel(IServiceScopeFactory scopes, ILogger<ApprovalViewModel> logger) : ObservableObject
{
    private TaskCompletionSource<Guid?> _result = new();
    private string _permission = string.Empty;

    public PinEntry Pin { get; } = new();

    [ObservableProperty]
    public partial string ActionDescription { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Username { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Completes with the approval id, or null when cancelled.</summary>
    public Task<Guid?> Result => _result.Task;

    public void Start(string permission)
    {
        _permission = permission;
        _result = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ActionDescription = Permissions.All.FirstOrDefault(p => p.Key == permission)?.Description ?? permission;
        Username = string.Empty;
        ErrorMessage = null;
        Pin.Clear();
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var grant = await scope.ServiceProvider.GetRequiredService<ApprovalService>()
                .ApproveAsync(_permission, Username, Pin.Value);
            _result.TrySetResult(grant.Id);
        }
        catch (Exception ex) when (ex is SignInFailedException or ForbiddenException or NotSignedInException
                                       or UniversalPOS.Application.Common.ValidationException)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Approval failed");
            ErrorMessage = CommandRunner.UnexpectedErrorMessage;
        }
        finally
        {
            Pin.Clear();
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void Cancel() => _result.TrySetResult(null);
}
