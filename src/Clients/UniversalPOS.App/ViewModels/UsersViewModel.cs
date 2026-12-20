using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

public sealed partial class UsersViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<ListRow> Users { get; } = [];

    [ObservableProperty]
    public partial ListRow? SelectedUser { get; set; }

    public async Task LoadAsync()
    {
        SelectedUser = null;
        var users = await RunAsync((sp, approvalId) => sp.GetRequiredService<UserManagementHandler>().ListAsync(approvalId));
        if (users is null)
        {
            return;
        }

        Users.Clear();
        foreach (var u in users.OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var state = !u.IsActive ? "disabled" : u.IsLocked ? "locked" : "active";
            Users.Add(new ListRow(u.Id, u.DisplayName, $"{u.Username} · {state}"));
        }
    }

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedUser is { } row)
        {
            SelectedUser = null;
            await navigator.GoToAsync(Routes.UserEdit, new Dictionary<string, object> { [Routes.IdParameter] = row.Id });
        }
    }

    [RelayCommand]
    private Task AddAsync() => navigator.GoToAsync(Routes.UserEdit);
}
