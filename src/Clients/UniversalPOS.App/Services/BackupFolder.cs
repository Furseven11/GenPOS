using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Backup;

namespace UniversalPOS.App.Services;

/// <summary>
/// Where this device keeps its own backup files: on Windows <c>Documents\TindahanMate Backups</c>; on Android the app's
/// folder on the device storage (<c>Android/data/com.universalpos.app/files/Backups</c>, reachable with a USB cable from a PC).
/// These copies protect against a damaged database or a bad update, not against losing the device: copy a file to a USB
/// stick or another device from time to time.
/// </summary>
public sealed class BackupFolder
{
    public const string Extension = ".tmbak";
    public const int AutomaticCopiesToKeep = 7;

    public string Path { get; } = Resolve();

    public static string FileName(string kind, DateTime local) =>
        $"TindahanMate-{kind}-{local.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}{Extension}";

    /// <summary>Removes the oldest automatic copies beyond <see cref="AutomaticCopiesToKeep"/>.</summary>
    public void PruneAutomatic()
    {
        foreach (var old in Directory.GetFiles(Path, "TindahanMate-auto-*" + Extension).OrderDescending(StringComparer.Ordinal).Skip(AutomaticCopiesToKeep))
        {
            File.Delete(old);
        }
    }

    private static string Resolve()
    {
#if WINDOWS
        var root = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var path = System.IO.Path.Combine(root, AppEdition.WindowsBackupFolderName);
#elif ANDROID
        var external = Android.App.Application.Context.GetExternalFilesDir(null)?.AbsolutePath;
        var path = System.IO.Path.Combine(external ?? FileSystem.AppDataDirectory, "Backups");
#else
        var path = System.IO.Path.Combine(FileSystem.AppDataDirectory, "Backups");
#endif
        Directory.CreateDirectory(path);
        return path;
    }
}

/// <summary>The daily automatic backup, run in the background after sign-in when it is due.</summary>
public sealed partial class AutoBackupService(IServiceScopeFactory scopes, BackupFolder folder, ILogger<AutoBackupService> logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(20);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Makes the automatic backup if it is on and due. Never throws: a failure is logged and tried again next time.</summary>
    public async Task RunIfDueAsync()
    {
        if (!await _gate.WaitAsync(0))
        {
            return;
        }

        var temp = System.IO.Path.Combine(folder.Path, $".writing-{Guid.NewGuid():N}{BackupFolder.Extension}");
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var backups = scope.ServiceProvider.GetRequiredService<BackupHandler>();
            if (!await backups.IsAutomaticDueAsync(Interval))
            {
                return;
            }

            BackupManifest? manifest;
            await using (var file = File.Create(temp))
            {
                manifest = await backups.WriteAutomaticAsync(file);
            }

            if (manifest is null)
            {
                File.Delete(temp);
                return;
            }

            File.Move(temp, System.IO.Path.Combine(folder.Path, BackupFolder.FileName("auto", DateTime.Now)), overwrite: true);
            folder.PruneAutomatic();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or Microsoft.Data.Sqlite.SqliteException or UniversalPOS.Application.Common.ValidationException)
        {
            LogFailed(logger, ex);
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Automatic backup failed; it is tried again later")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}

/// <summary>Messages about backups shown in more than one screen.</summary>
public static class BackupTexts
{
    public static string Kind(BackupKind kind) => kind switch
    {
        BackupKind.Move => "Move file",
        BackupKind.Automatic => "Automatic backup",
        _ => "Backup",
    };

    public static string Restored(RestoreOutcome outcome)
    {
        var m = outcome.Manifest;
        var text = outcome.Mode == RestoreMode.CopyMasterData
            ? $"Products, customers, suppliers, users and settings of {m.BusinessName} were copied. This device is a new counter with its own "
              + "numbers; it has none of the other device's sales or stock. Sign in with the same username and PIN as on the other device."
            : $"Everything from {m.DeviceName} ({m.BusinessName}, saved {m.CreatedAt.ToLocalTime():MMM d, yyyy h:mm tt}) is on this device now, "
              + "and it continues the same numbers. Sign in with the same username and PIN as before.";
        if (outcome.SkippedSalesNumbers is { } skipped)
        {
            text += $" Receipt numbers {skipped.First:0000000000} to {skipped.Last:0000000000} were issued on the old device after the backup; "
                    + "this device continues after them, and the skip is recorded in the e-journal.";
        }

        if (outcome.Mode == RestoreMode.Everything)
        {
            text += " If the business was linked to a cloud account, link this device again under App settings › Cloud account.";
        }

        return text;
    }
}
