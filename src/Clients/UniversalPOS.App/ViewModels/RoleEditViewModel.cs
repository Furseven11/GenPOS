using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>Add or edit a role and its permissions. The Owner role cannot be changed.</summary>
public sealed partial class RoleEditViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<SelectableItem> Permissions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNew), nameof(IsExisting), nameof(Heading))]
    public partial Guid? RoleId { get; set; }

    public bool IsNew => RoleId is null;

    public bool IsExisting => RoleId is not null;

    public string Heading => IsNew ? "Add role" : "Edit role";

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool IsOwnerRole { get; set; }

    [ObservableProperty]
    public partial bool IsSystem { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;

    public bool IsEditable => !IsOwnerRole;

    public async Task LoadAsync(Guid? roleId)
    {
        RoleId = roleId;
        RoleSummary? role = null;
        if (roleId is not null)
        {
            var roles = await RunAsync((sp, _) => sp.GetRequiredService<RoleManagementHandler>().ListAsync());
            role = roles?.FirstOrDefault(r => r.Id == roleId);
        }

        Code = role?.Code ?? string.Empty;
        Name = role?.Name ?? string.Empty;
        IsOwnerRole = role?.IsOwner ?? false;
        IsSystem = role?.IsSystem ?? false;
        IsActive = role?.IsActive ?? true;

        Permissions.Clear();
        foreach (var p in Domain.Identity.Permissions.All)
        {
            var selected = IsOwnerRole || (role?.Permissions.Contains(p.Key) ?? false);
            Permissions.Add(new SelectableItem(Guid.Empty, p.Key, p.Description, p.Key, selected, IsEditable));
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var keys = Permissions.Where(p => p.IsSelected).Select(p => p.Key).ToList();
        var roleId = RoleId;
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            var handler = sp.GetRequiredService<RoleManagementHandler>();
            if (roleId is null)
            {
                await handler.CreateAsync(new CreateRoleCommand(Code, Name, keys, approvalId));
            }
            else
            {
                await handler.UpdateAsync(new UpdateRoleCommand(roleId.Value, Name, keys, approvalId));
            }
        });
        if (ok)
        {
            await navigator.BackAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleActiveAsync()
    {
        if (RoleId is not { } id)
        {
            return;
        }

        var activate = !IsActive;
        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<RoleManagementHandler>().SetActiveAsync(new SetRoleActiveCommand(id, activate, approvalId))))
        {
            IsActive = activate;
        }
    }
}
