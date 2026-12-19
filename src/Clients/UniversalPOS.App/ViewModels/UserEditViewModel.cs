using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Add or edit a user: name, stores, roles, PIN, optional password, unlock, disable.
/// Roles picked here apply in all of the user's stores (per-store roles are possible in the data, not yet in the UI).
/// </summary>
public sealed partial class UserEditViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<SelectableItem> Branches { get; } = [];

    public ObservableCollection<SelectableItem> Roles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNew), nameof(IsExisting), nameof(Heading))]
    public partial Guid? UserId { get; set; }

    public bool IsNew => UserId is null;

    public bool IsExisting => UserId is not null;

    public string Heading => IsNew ? "Add user" : "Edit user";

    [ObservableProperty]
    public partial string Username { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLocked { get; set; }

    [ObservableProperty]
    public partial bool HasPassword { get; set; }

    public async Task LoadAsync(Guid? userId)
    {
        UserId = userId;
        Pin = Password = string.Empty;
        var data = await RunAsync(async (sp, approvalId) =>
        {
            var branches = await sp.GetRequiredService<BusinessAdministrationHandler>().ListBranchesAsync();
            var roles = await sp.GetRequiredService<RoleManagementHandler>().ListAsync();
            UserSummary? user = null;
            if (userId is not null)
            {
                var users = await sp.GetRequiredService<UserManagementHandler>().ListAsync(approvalId);
                user = users.FirstOrDefault(u => u.Id == userId);
            }

            return (branches, roles, user);
        });
        if (data.branches is null || data.roles is null)
        {
            return;
        }

        var user = data.user;
        Username = user?.Username ?? string.Empty;
        DisplayName = user?.DisplayName ?? string.Empty;
        IsActive = user?.IsActive ?? true;
        IsLocked = user?.IsLocked ?? false;
        HasPassword = user?.HasPassword ?? false;
        Status = user is null ? string.Empty
            : !user.IsActive ? "Disabled"
            : user.IsLocked ? "Locked after too many wrong PINs"
            : "Active";

        Branches.Clear();
        foreach (var b in data.branches.Where(b => b.IsActive))
        {
            var selected = user is null ? b.IsCurrent : user.BranchIds.Contains(b.Id);
            Branches.Add(new SelectableItem(b.Id, b.Code, b.Name, b.Code, selected));
        }

        Roles.Clear();
        foreach (var r in data.roles.Where(r => r.IsActive))
        {
            var selected = user?.Roles.Any(a => a.RoleId == r.Id) ?? false;
            Roles.Add(new SelectableItem(r.Id, r.Code, r.Name, r.IsOwner ? "Can do everything" : null, selected));
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var branchIds = Branches.Where(b => b.IsSelected).Select(b => b.Id).ToList();
        var roles = Roles.Where(r => r.IsSelected).Select(r => new RoleAssignmentInput(r.Id, null)).ToList();
        var userId = UserId;
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            var handler = sp.GetRequiredService<UserManagementHandler>();
            if (userId is null)
            {
                await handler.CreateAsync(new CreateUserCommand(Username, DisplayName, Pin,
                    string.IsNullOrEmpty(Password) ? null : Password, branchIds, roles, approvalId));
            }
            else
            {
                await handler.UpdateAsync(new UpdateUserCommand(userId.Value, DisplayName, branchIds, roles, approvalId));
            }
        });
        if (ok)
        {
            Pin = Password = string.Empty;
            await navigator.BackAsync();
        }
    }

    [RelayCommand]
    private async Task ResetPinAsync()
    {
        if (UserId is not { } id)
        {
            return;
        }

        var pin = Pin;
        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<UserManagementHandler>().ResetPinAsync(new ResetUserPinCommand(id, pin, approvalId))))
        {
            Pin = string.Empty;
            Notify.Show(NoticeKind.Success, "PIN changed. The user can sign in with the new PIN.");
        }
    }

    [RelayCommand]
    private async Task SetPasswordAsync()
    {
        if (UserId is not { } id)
        {
            return;
        }

        var password = string.IsNullOrEmpty(Password) ? null : Password;
        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<UserManagementHandler>().SetPasswordAsync(new SetUserPasswordCommand(id, password, approvalId))))
        {
            Password = string.Empty;
            HasPassword = password is not null;
            Notify.Show(NoticeKind.Success, password is null ? "Password removed." : "Password set.");
        }
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        if (UserId is not { } id)
        {
            return;
        }

        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<UserManagementHandler>().UnlockAsync(new UnlockUserCommand(id, approvalId))))
        {
            IsLocked = false;
            Status = IsActive ? "Active" : "Disabled";
            Notify.Show(NoticeKind.Success, "User unlocked.");
        }
    }

    [RelayCommand]
    private async Task ToggleActiveAsync()
    {
        if (UserId is not { } id)
        {
            return;
        }

        var activate = !IsActive;
        if (!activate && !await navigator.ConfirmAsync("Disable user", $"Disable {DisplayName}? They will not be able to sign in."))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<UserManagementHandler>().SetActiveAsync(new SetUserActiveCommand(id, activate, approvalId))))
        {
            IsActive = activate;
            Status = activate ? "Active" : "Disabled";
        }
    }
}
