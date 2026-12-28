using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.App.ViewModels;

/// <summary>The store's last-piece check (docs/SPRINT-21.md): on or off, from how many pieces, and what an offline till does.</summary>
public sealed partial class LastPieceViewModel(CommandRunner runner) : PageViewModel(runner)
{
    /// <summary>Same order as <see cref="OfflineIndex"/>.</summary>
    public IReadOnlyList<string> OfflineChoices { get; } = ["Warn and sell (recommended)", "Ask for a manager"];

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial string AlmostOutText { get; set; } = "5";

    [ObservableProperty]
    public partial int OfflineIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLinked))]
    public partial bool IsLinked { get; set; } = true;

    public bool IsNotLinked => !IsLinked;

    public async Task LoadAsync()
    {
        if (await RunAsync((sp, _) => sp.GetRequiredService<LastPieceSettingsHandler>().GetAsync()) is not { } s)
        {
            return;
        }

        IsOn = s.Rules.Enabled;
        AlmostOutText = s.Rules.AlmostOut.ToString("0.###", CultureInfo.CurrentCulture);
        OfflineIndex = s.Rules.OfflineNeedsManager ? 1 : 0;
        IsLinked = s.CanChange;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!Numbers.TryParse(AlmostOutText, out var almostOut))
        {
            ErrorMessage = "Enter the number of pieces as a number.";
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<LastPieceSettingsHandler>().SaveAsync(
                new SaveLastPieceCommand(IsOn, almostOut, OfflineIndex == 1, approvalId))))
        {
            Notify.Show(NoticeKind.Success, IsOn ? "Last-piece check is on for this branch." : "Last-piece check is off for this branch.");
        }
    }
}
