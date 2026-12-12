using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Pages;

namespace UniversalPOS.App.Services.Ui;

/// <summary>Shows the manager approval screen over the current screen and waits for the result.</summary>
public sealed class ApprovalPrompt(IServiceProvider services) : IApprovalPrompt
{
    public async Task<Guid?> RequestAsync(string permission, CancellationToken cancellationToken = default)
    {
        var page = services.GetRequiredService<ApprovalPage>();
        page.ViewModel.Start(permission);
        await MainThread.InvokeOnMainThreadAsync(() => Shell.Current.Navigation.PushModalAsync(page));
        try
        {
            return await page.ViewModel.Result.WaitAsync(cancellationToken);
        }
        finally
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var modals = Shell.Current.Navigation.ModalStack;
                if (modals.Count > 0 && ReferenceEquals(modals[^1], page))
                {
                    await Shell.Current.Navigation.PopModalAsync();
                }
            });
        }
    }
}
