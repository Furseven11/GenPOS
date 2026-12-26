using System.Globalization;
using System.Reflection;
using UniversalPOS.Application.Devices;
using UniversalPOS.Infrastructure.Cloud;

namespace UniversalPOS.App.Services;

/// <summary>
/// Last-resort crash log for failures before or outside the UI (e.g. the Windows app closing silently at start).
/// Writes exception type, message and stack trace only, never business data, to the app's local data folder.
/// </summary>
public static class StartupCrashLog
{
    public static string LogPath
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppEdition.CrashLogFolderName);
            return Path.Combine(dir, "crash.log");
        }
    }

    /// <summary>The same problems as names only, for the provider (sent with the next upload).</summary>
    public static IAppProblemLog Problems { get; } = new AppProblemFile(Path.Combine(Path.GetDirectoryName(LogPath)!, "problems.json"), VersionOfApp());

    public static void Write(string stage, Exception? ex)
    {
        if (ex is not null)
        {
            Problems.Add(ex);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath,
                $"[{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)}] {stage}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // Nothing else we can do; never let crash logging crash the app.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // Read from the program itself: a crash can come before MAUI is ready to say it.
    private static string VersionOfApp() =>
        typeof(StartupCrashLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";

    public static void HookUnhandledExceptions()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Write("TaskScheduler.UnobservedTaskException", e.Exception);
    }
}
