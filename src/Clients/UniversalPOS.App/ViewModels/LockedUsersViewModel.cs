using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>Users locked after too many wrong PINs. For managers, who may unlock but not manage users.</summary>
public sealed partial class LockedUsersViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<ListRow> Users { get; } = [];

    [ObservableProperty]
    public partial ListRow? SelectedUser { get; set; }

    public async Task LoadAsync()
    {
        SelectedUser = null;
        var users = await RunAsync((sp, approvalId) => sp.GetRequiredService<UserManagementHandler>().ListLockedAsync(approvalId));
        if (users is null)
        {
            return;
        }

        Users.Clear();
        foreach (var u in users)
        {
            Users.Add(new ListRow(u.Id, u.DisplayName, $"{u.Username} · locked"));
        }

        if (Users.Count == 0)
        {
            InfoMessage = "No users are locked.";
        }
    }

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedUser is not { } row)
        {
            return;
        }

        SelectedUser = null;
        if (!await navigator.ConfirmAsync("Unlock user", $"Unlock {row.Title}?"))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<UserManagementHandler>().UnlockAsync(new UnlockUserCommand(row.Id, approvalId))))
        {
            Users.Remove(row);
            Notify.Show(NoticeKind.Success, $"{row.Title} can sign in again.");
        }
    }
}
