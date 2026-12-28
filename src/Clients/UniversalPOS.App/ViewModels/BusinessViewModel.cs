using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>Business profile and stores (branches).</summary>
public sealed partial class BusinessViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private IReadOnlyList<BranchSummary> _branches = [];

    public ObservableCollection<ListRow> Branches { get; } = [];

    [ObservableProperty]
    public partial string BusinessCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LegalName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TradeName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BusinessType { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ListRow? SelectedBranch { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewBranch), nameof(IsExistingBranch), nameof(BranchHeading))]
    public partial Guid? EditingBranchId { get; set; }

    public bool IsNewBranch => EditingBranchId is null;

    public bool IsExistingBranch => EditingBranchId is not null;

    public string BranchHeading => IsNewBranch ? "Add a branch" : "Edit branch";

    [ObservableProperty]
    public partial string BranchCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchAddress { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var data = await RunAsync(async (sp, _) =>
        {
            var handler = sp.GetRequiredService<BusinessAdministrationHandler>();
            return (profile: await handler.GetProfileAsync(), branches: await handler.ListBranchesAsync());
        });
        if (data.profile is null || data.branches is null)
        {
            return;
        }

        BusinessCode = data.profile.Code;
        LegalName = data.profile.LegalName;
        TradeName = data.profile.TradeName ?? string.Empty;
        BusinessType = data.profile.BusinessType ?? string.Empty;
        _branches = data.branches;
        Branches.Clear();
        foreach (var b in _branches)
        {
            var notes = (b.IsCurrent ? " · this device" : string.Empty) + (b.IsActive ? string.Empty : " · closed");
            Branches.Add(new ListRow(b.Id, b.Name, b.Code + notes));
        }

        NewBranch();
    }

    partial void OnSelectedBranchChanged(ListRow? value)
    {
        if (value is null || _branches.FirstOrDefault(b => b.Id == value.Id) is not { } branch)
        {
            return;
        }

        EditingBranchId = branch.Id;
        BranchCode = branch.Code;
        BranchName = branch.Name;
        BranchAddress = branch.Address ?? string.Empty;
    }

    [RelayCommand]
    private void NewBranch()
    {
        SelectedBranch = null;
        EditingBranchId = null;
        BranchCode = BranchName = BranchAddress = string.Empty;
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<BusinessAdministrationHandler>().UpdateProfileAsync(
                new UpdateBusinessProfileCommand(LegalName, NullIfEmpty(TradeName), NullIfEmpty(BusinessType), approvalId))))
        {
            Notify.Show(NoticeKind.Success, "Business details saved.");
        }
    }

    [RelayCommand]
    private async Task SaveBranchAsync()
    {
        var id = EditingBranchId;
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            var handler = sp.GetRequiredService<BusinessAdministrationHandler>();
            if (id is null)
            {
                await handler.CreateBranchAsync(new CreateBranchCommand(BranchCode, BranchName, NullIfEmpty(BranchAddress), approvalId));
            }
            else
            {
                await handler.UpdateBranchAsync(new UpdateBranchCommand(id.Value, BranchName, NullIfEmpty(BranchAddress), approvalId));
            }
        });
        if (ok)
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Branch saved.");
        }
    }

    [RelayCommand]
    private async Task CloseBranchAsync()
    {
        if (EditingBranchId is not { } id
            || !await navigator.ConfirmAsync("Close branch", $"Close {BranchName}? Its records are kept."))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<BusinessAdministrationHandler>().CloseBranchAsync(new CloseBranchCommand(id, approvalId))))
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Branch closed.");
        }
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
