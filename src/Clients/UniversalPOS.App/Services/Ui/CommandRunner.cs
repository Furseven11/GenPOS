using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// Runs an Application command in its own DI scope and turns the expected failures into messages a cashier can
/// read. When the command needs a manager's approval, it asks for one and retries the command once with the
/// approval id. The Application layer always re-checks permissions; this class only drives the UI.
/// </summary>
public sealed class CommandRunner(
    IServiceScopeFactory scopes,
    IApprovalPrompt approvals,
    ISessionScreens sessionScreens,
    INotifier notifier,
    IAppProblemLog problems,
    ILogger<CommandRunner> logger)
{
    /// <summary>Toasts and confirmations, shared by every screen (see <see cref="INotifier"/>).</summary>
    public INotifier Notifier { get; } = notifier;

    public const string UnexpectedErrorMessage = "Something went wrong and the change was not saved. Please try again.";

    /// <summary>Runs the command. Returns null on success, otherwise a message to show.</summary>
    public async Task<string?> RunAsync(Func<IServiceProvider, Guid?, Task> command)
    {
        var (_, error) = await RunAsync<bool>(async (sp, approvalId) =>
        {
            await command(sp, approvalId);
            return true;
        });
        return error;
    }

    /// <summary>For something on the side that nobody waits for: no message and no other screen when it fails, only a log line.</summary>
    public async Task<T?> RunQuietlyAsync<T>(Func<IServiceProvider, Task<T>> command)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await command(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogInformation(ex, "A command on the side failed");
            return default;
        }
    }

    /// <summary>
    /// Like <see cref="RunAsync{T}"/>, away from the screen's thread. SQLite does its work synchronously even through async calls, so a screen that
    /// reads a lot would otherwise stand still, or not even be drawn, until everything is read. Not for commands that touch the screen.
    /// </summary>
    public Task<(T? Value, string? Error)> ReadAsync<T>(Func<IServiceProvider, Task<T>> command) =>
        RunAsync((sp, _) => Task.Run(() => command(sp)));

    /// <summary>Runs a command that returns a value. On failure, Value is default and Error says why.</summary>
    public async Task<(T? Value, string? Error)> RunAsync<T>(Func<IServiceProvider, Guid?, Task<T>> command)
    {
        Guid? approvalId = null;
        while (true)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var value = await command(scope.ServiceProvider, approvalId);
                return (value, null);
            }
            catch (ApprovalRequiredException ex) when (approvalId is null && ex.Permission.Length > 0)
            {
                approvalId = await approvals.RequestAsync(ex.Permission);
                if (approvalId is null)
                {
                    return (default, "Not done: a manager's approval is needed.");
                }
            }
            catch (ForbiddenException ex)
            {
                return (default, ex.Message);
            }
            catch (NotSignedInException ex)
            {
                await sessionScreens.ShowForCurrentStateAsync();
                return (default, ex.Message);
            }
            catch (Exception ex) when (ex is ValidationException or SignInFailedException or CloudRequestException
                                       or UniversalPOS.Application.Backup.BackupPassphraseException)
            {
                return (default, ex.Message);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                logger.LogWarning(ex, "Cloud request failed");
                return (default, "Could not reach the cloud. Check the internet connection and try again.");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Command failed");
                problems.Add(ex);
                return (default, UnexpectedErrorMessage);
            }
        }
    }
}

/// <summary>Shows the sign-in or lock screen that matches the current session.</summary>
public interface ISessionScreens
{
    Task ShowForCurrentStateAsync();
}
