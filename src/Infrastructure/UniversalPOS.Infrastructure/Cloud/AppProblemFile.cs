using System.Text.Json;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>
/// Keeps the app's problems in a small file until they are sent. A file and not the database, because the database may be what
/// failed, and a crash leaves no time for more. Holds the first 20: an app that keeps failing must not fill the device.
/// </summary>
public sealed class AppProblemFile(string path, string appVersion) : IAppProblemLog
{
    private readonly Lock _gate = new();

    public void Add(Exception error)
    {
        try
        {
            var problem = AppProblems.Describe(error, appVersion);
            lock (_gate)
            {
                if (problem.IsClean() && Load().Count < AppProblemDto.MaxPerReport)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.AppendAllText(path, JsonSerializer.Serialize(problem) + "\n");
                }
            }
        }
#pragma warning disable CA1031 // the first error is the one that matters
        catch (Exception)
#pragma warning restore CA1031
        {
            // Nothing else can be done here.
        }
    }

    public IReadOnlyList<AppProblemDto> Read()
    {
        lock (_gate)
        {
            return Load();
        }
    }

    public void Remove(int count)
    {
        lock (_gate)
        {
            var left = Load().Skip(count).Select(p => JsonSerializer.Serialize(p) + "\n");
            File.WriteAllText(path, string.Concat(left));
        }
    }

    private List<AppProblemDto> Load()
    {
        try
        {
            return File.ReadLines(path).Select(Parse).OfType<AppProblemDto>().Where(p => p.IsClean()).Take(AppProblemDto.MaxPerReport).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static AppProblemDto? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<AppProblemDto>(line);
        }
        catch (JsonException)
        {
            return null; // a line cut off by the crash itself
        }
    }
}
