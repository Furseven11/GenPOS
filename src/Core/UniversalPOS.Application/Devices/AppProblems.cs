using System.Diagnostics;
using System.Text.RegularExpressions;
using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Application.Devices;

/// <summary>Problems of the app that wait on this device until the next upload (Sprint 18).</summary>
public interface IAppProblemLog
{
    /// <summary>Never throws: it is called while something else is already failing.</summary>
    void Add(Exception error);

    IReadOnlyList<AppProblemDto> Read();

    /// <summary>Takes out the oldest ones, after they were sent.</summary>
    void Remove(int count);
}

/// <summary>Turns an error into the names the provider may see.</summary>
public static partial class AppProblems
{
    private const string OwnCode = "UniversalPOS.";

    public static AppProblemDto Describe(Exception error, string appVersion)
    {
        ArgumentNullException.ThrowIfNull(error);
        var cause = error is AggregateException or System.Reflection.TargetInvocationException && error.InnerException is { } inner ? inner : error;
        return new AppProblemDto(Cut(PlaceOf(cause) ?? PlaceOf(error) ?? "App", 100), Cut(Clean(cause.GetType().Name), 80), Digits(appVersion));
    }

    /// <summary>The nearest of our own methods. An async method and a lambda are named after the method they were written in.</summary>
    private static string? PlaceOf(Exception error)
    {
        foreach (var frame in new StackTrace(error, false).GetFrames())
        {
            if (DiagnosticMethodInfo.Create(frame) is not { DeclaringTypeName: { } type } method || !type.StartsWith(OwnCode, StringComparison.Ordinal))
            {
                continue;
            }

            var names = type.Split('+');
            var written = Written().Match(string.Join('+', names.Skip(1)) + "+" + method.Name);
            return Clean(names[0].Split('.')[^1]) + "." + (written.Success ? written.Groups[1].Value : Clean(method.Name.TrimStart('.')));
        }

        return null;
    }

    private static string Clean(string name) => NotAName().Replace(name.Split('`', '[')[0], "_");

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];

    private static string Digits(string version) => VersionStart().Match(version ?? string.Empty) is { Success: true } m ? m.Value : "0";

    [GeneratedRegex("<([A-Za-z0-9_]+)>")]
    private static partial Regex Written();

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex NotAName();

    [GeneratedRegex(@"^[0-9]{1,5}(\.[0-9]{1,5}){0,3}")]
    private static partial Regex VersionStart();
}
