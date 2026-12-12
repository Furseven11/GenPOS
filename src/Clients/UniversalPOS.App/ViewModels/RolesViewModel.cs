using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

public sealed partial class RolesViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<ListRow> Roles { get; } = [];

    [ObservableProperty]
    public partial ListRow? SelectedRole { get; set; }

    public async Task LoadAsync()
    {
        SelectedRole = null;
        var roles = await RunAsync((sp, _) => sp.GetRequiredService<RoleManagementHandler>().ListAsync());
        if (roles is null)
        {
            return;
        }

        Roles.Clear();
        foreach (var r in roles)
        {
            var kind = r.IsOwner ? "owner" : r.IsSystem ? "built-in" : "custom";
            var state = r.IsActive ? string.Empty : " · disabled";
            Roles.Add(new ListRow(r.Id, r.Name, $"{kind} · {r.Permissions.Count} permissions{state}"));
        }
    }

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedRole is { } row)
        {
            SelectedRole = null;
            await navigator.GoToAsync(Routes.RoleEdit, new Dictionary<string, object> { [Routes.IdParameter] = row.Id });
        }
    }

    [RelayCommand]
    private Task AddAsync() => navigator.GoToAsync(Routes.RoleEdit);
}
