using Serilog;
using Serilog.Formatting.Compact;

namespace UniversalPOS.Web;

/// <summary>
/// Keeps the log in files as well, so it can be searched later (deployment/cloud/scripts/tm-logs.sh). The log that Docker
/// keeps is lost with every update, because an update makes new containers. Used by the Cloud API and both portals.
/// </summary>
public static class LogFiles
{
    public const string PathSetting = "Logs:Path";

    /// <summary>One file a day, for 30 days, at most 1 GB. Off while <c>Logs:Path</c> is empty, as on a developer's PC.</summary>
    public static LoggerConfiguration WriteToFiles(this LoggerConfiguration logger, IConfiguration configuration, string service)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration[PathSetting] is not { Length: > 0 } folder ? logger
            : logger.Enrich.WithProperty("Service", service).WriteTo.File(new RenderedCompactJsonFormatter(), Path.Combine(folder, service + "-.json"), rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 32 * 1024 * 1024, rollOnFileSizeLimit: true, retainedFileCountLimit: 30);
    }
}
