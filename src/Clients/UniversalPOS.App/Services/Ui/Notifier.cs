using Microsoft.Extensions.Logging;
using UniversalPOS.App.Controls;

namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// Shows toasts in the <see cref="ToastHost"/> of the screen on show, and asks for confirmation with the system dialog
/// (keyboard and screen-reader friendly on both Android and Windows). When a screen has no toast area, errors and
/// warnings fall back to a dialog so they are never lost; success and info are then only logged.
/// </summary>
public sealed class Notifier(INavigator navigator, ILogger<Notifier> logger) : INotifier
{
    public void Show(NoticeKind kind, string message, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var host = ToastHost.Active();
                var key = (title ?? string.Empty) + "\n" + message;
                if (host is null)
                {
                    if (kind is NoticeKind.Error or NoticeKind.Warning)
                    {
                        await navigator.AlertAsync(title ?? (kind == NoticeKind.Error ? "Not done" : "Please check"), message);
                    }

                    return;
                }

                if (host.Refresh(key))
                {
                    return;
                }

                SemanticScreenReader.Announce(message);
                await host.ShowAsync(kind, title, message);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                // A toast must never break the screen; keep a note for support.
                logger.LogWarning(ex, "Could not show a {Kind} message", kind);
            }
        });
    }

    public Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Cancel") =>
        navigator.ConfirmAsync(title, message, accept, cancel);
}
