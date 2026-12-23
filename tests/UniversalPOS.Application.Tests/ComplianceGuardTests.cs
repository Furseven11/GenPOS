using System.Text.RegularExpressions;

namespace UniversalPOS.Application.Tests;

/// <summary>
/// BIR guard (docs/COMPLIANCE-PH.md): until a terminal is registered (Phase 12), nothing in the app may print or
/// display the word "Invoice". "Official Receipt" must never be used at all.
/// </summary>
public partial class ComplianceGuardTests
{
    [Fact]
    public void App_ui_and_code_do_not_contain_invoice_or_official_receipt()
    {
        var root = FindRepoRoot();
        var appDir = Path.Combine(root, "src", "Clients", "UniversalPOS.App");
        var offenders = Directory.EnumerateFiles(appDir, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal) ||
                        f.EndsWith(".json", StringComparison.Ordinal) || f.EndsWith(".xml", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => ForbiddenWords().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();

        offenders.ShouldBeEmpty();
    }

    internal static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "UniversalPOS.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex(@"invoice|official\s+receipt", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenWords();
}
