using System.Globalization;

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
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UniversalPOS");
            return Path.Combine(dir, "crash.log");
        }
    }

    public static void Write(string stage, Exception? ex)
    {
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

    public static void HookUnhandledExceptions()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Write("TaskScheduler.UnobservedTaskException", e.Exception);
    }
}
