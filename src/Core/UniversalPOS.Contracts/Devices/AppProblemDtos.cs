using System.Text.RegularExpressions;

namespace UniversalPOS.Contracts.Devices;

/// <summary>
/// Something went wrong inside the app on a device (Sprint 18). Only where in the program and which kind of error: never the
/// error's message, a record or what somebody typed, because the provider reads these.
/// </summary>
/// <param name="Place">Class and method, for example <c>SaveSaleHandler.HandleAsync</c>.</param>
/// <param name="Kind">The type of the error, for example <c>NullReferenceException</c>.</param>
/// <param name="AppVersion">The version that was running, for example 0.29.0.</param>
public sealed partial record AppProblemDto(string Place, string Kind, string AppVersion)
{
    public const int MaxPerReport = 20;

    /// <summary>Names of code and a version number only. Checked on the device and again on the server.</summary>
    public bool IsClean() => Place is not null && Kind is not null && AppVersion is not null
        && Name().IsMatch(Place) && Place.Length <= 100 && Name().IsMatch(Kind) && Kind.Length <= 80 && Version().IsMatch(AppVersion);

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]*\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"^[0-9]{1,5}(\.[0-9]{1,5}){0,3}\z")]
    private static partial Regex Version();
}

public sealed record ReportAppProblemsRequest(IReadOnlyList<AppProblemDto> Problems);
