using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Pages;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// Keeps the screen in step with the session: a locked session gets the lock screen over the current screen
/// (so the cashier returns to the same place), and a signed-out session goes back to Sign in.
/// </summary>
public sealed class SessionScreens(ICurrentSession session, IServiceProvider services, ILogger<SessionScreens> logger)
    : ISessionScreens
{
    // Screens that are allowed without a signed-in user.
    private static readonly string[] PublicRoutes = ["//startup", "//firstrun", "//firstuser", "//signin", "//kiosk", "joinaccount", "setupkiosk"];

    private ContentPage? _lockPage;
    private bool _attached;

    public void Attach()
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        session.Changed += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await ShowSafelyAsync());
    }

    public Task ShowForCurrentStateAsync() => MainThread.InvokeOnMainThreadAsync(ShowSafelyAsync);

    private async Task ShowSafelyAsync()
    {
        try
        {
            await ShowCoreAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            logger.LogError(ex, "Could not switch the session screen");
        }
    }

    private async Task ShowCoreAsync()
    {
        if (Shell.Current is not { } shell)
        {
            return;
        }

        if (session.Current is null)
        {
            await CloseLockAsync(shell);
            var location = shell.CurrentState?.Location?.OriginalString ?? string.Empty;
            if (!PublicRoutes.Any(r => location.Contains(r, StringComparison.OrdinalIgnoreCase)))
            {
                await shell.GoToAsync(Routes.SignIn);
            }
        }
        else if (session.IsLocked)
        {
            if (_lockPage is null)
            {
                // Phones get their own layout, like the sign-in screen (AppShell). Same view model, same checks.
                _lockPage = DeviceInfo.Current.Idiom == DeviceIdiom.Phone
                    ? services.GetRequiredService<LockPhonePage>()
                    : services.GetRequiredService<LockPage>();
                ((LockViewModel)_lockPage.BindingContext).Refresh();
                await shell.Navigation.PushModalAsync(_lockPage, animated: false);
            }
        }
        else
        {
            await CloseLockAsync(shell);
        }
    }

    private async Task CloseLockAsync(Shell shell)
    {
        if (_lockPage is null)
        {
            return;
        }

        var page = _lockPage;
        _lockPage = null;
        var modals = shell.Navigation.ModalStack;
        if (modals.Count > 0 && ReferenceEquals(modals[^1], page))
        {
            await shell.Navigation.PopModalAsync(animated: false);
        }
    }
}
