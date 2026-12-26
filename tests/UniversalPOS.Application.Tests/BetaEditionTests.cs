using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace UniversalPOS.Application.Tests;

/// <summary>
/// The Beta app and the Beta server sit beside the live ones (docs/BETA.md). These keep them apart: a live name in Beta would let
/// a test touch real records, and a changed live name would make installed apps lose sight of their data.
/// </summary>
public partial class BetaEditionTests
{
    private static readonly string Root = ComplianceGuardTests.FindRepoRoot();
    private static readonly string App = Path.Combine(Root, "src", "Clients", "UniversalPOS.App");

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([Root, .. path]));

    [Fact]
    public void The_live_app_keeps_its_identity_and_holds_nothing_of_beta()
    {
        var project = XDocument.Load(Path.Combine(App, "UniversalPOS.App.csproj"));
        string Live(string name) => project.Descendants(name).Single(e => e.Parent!.Attribute("Condition") is null).Value;
        Live("ApplicationId").ShouldBe("com.universalpos.app");
        Live("ApplicationTitle").ShouldBe("TindahanMate POS");

        // Everything of Beta stands under its switch.
        var beta = project.Descendants().Where(e => e.Name.LocalName is "AssemblyName" or "DefineConstants"
            || ((string?)e.Attribute("Include"))?.Contains("beta", StringComparison.OrdinalIgnoreCase) == true
            || ((string?)e.Attribute("Include"))?.Contains("SampleStore", StringComparison.Ordinal) == true).ToList();
        beta.Count.ShouldBe(4);
        beta.ShouldAllBe(e => (string?)e.Parent!.Attribute("Condition") == "'$(Beta)' == 'true'");
        project.Descendants("Compile").Single(e => (string?)e.Attribute("Remove") == @"Beta\**").Parent!.Attribute("Condition")!.Value
            .ShouldBe("'$(Beta)' != 'true'");
    }

    [Fact]
    public void Every_name_on_the_device_differs_between_live_and_beta()
    {
        var code = Read("src", "Clients", "UniversalPOS.App", "Services", "AppEdition.cs");
        var parts = code.Split("#else");
        parts.Length.ShouldBe(2);
        Dictionary<string, string> Names(string part) => ConstText().Matches(part).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        var beta = Names(parts[0]);
        var live = Names(parts[1]);

        live.ShouldBe(new Dictionary<string, string>
        {
            // Installed apps find their data by these. Never change them.
            ["ProductName"] = "TindahanMate POS",
            ["WindowsInstanceName"] = @"Local\com.universalpos.app",
            ["WindowsDeviceKeyName"] = "UniversalPOS.DeviceIdentity.v1",
            ["WindowsBackupFolderName"] = "TindahanMate Backups",
            ["CrashLogFolderName"] = "UniversalPOS",
            ["SelfOrderPort"] = "5190",
        }, ignoreOrder: true);
        beta.Keys.ShouldBe(live.Keys, ignoreOrder: true);
        beta.ShouldAllBe(b => live[b.Key] != b.Value);
    }

    [Fact]
    public void The_beta_app_talks_to_the_beta_server_only()
    {
        var live = Addresses(Read("src", "Clients", "UniversalPOS.App", "appsettings.json"));
        var beta = Addresses(Read("src", "Clients", "UniversalPOS.App", "appsettings.beta.json"));

        beta.Keys.ShouldBe(live.Keys, ignoreOrder: true); // an address left out would fall back to the live server
        beta.Values.ShouldAllBe(a => a.StartsWith("https://pos-beta.fourseventechnology.com/", StringComparison.Ordinal));
        live.Values.ShouldAllBe(a => a.StartsWith("https://pos.fourseventechnology.com/", StringComparison.Ordinal));
    }

    [Fact]
    public void The_beta_installer_is_another_program_for_windows()
    {
        var ids = AppGuid().Matches(Read("build", "windows", "TindahanMatePOS.iss")).Select(m => m.Groups[1].Value).ToList();
        ids.Count.ShouldBe(2);
        ids[0].ShouldNotBe(ids[1]);
        ids[1].ShouldBe("6E0B3C52-8D7A-4F1E-9B2C-5A41D7E3F190"); // live: never changes
    }

    /// <summary>A new container, volume or network in the live file must get its own name in the Beta file.</summary>
    [Fact]
    public void Every_named_part_of_the_server_has_its_own_name_in_beta()
    {
        var live = Read("deployment", "cloud", "docker-compose.yml").ReplaceLineEndings("\n");
        var beta = Read("deployment", "cloud", "docker-compose.beta.yml").ReplaceLineEndings("\n");
        static List<string> Named(string text) => ServerName().Matches(text).Select(m => m.Groups[1].Value).ToList();
        var liveNames = Named(live);
        liveNames.Count.ShouldBeGreaterThan(12);
        Named(beta).Order().ShouldBe(liveNames.Select(n => n.Replace("tm-", "tm-beta-", StringComparison.Ordinal)).Order());

        // Every image of ours, every open port and the fixed address too.
        OwnImage().Matches(beta).Count.ShouldBe(OwnImage().Matches(live).Count);
        beta.ShouldNotContain(":local");
        PortsBlock().Matches(beta).Count.ShouldBe(PortsBlock().Matches(live).Count);
        beta.Split("ports: !override").Length.ShouldBe(PortsBlock().Matches(live).Count + 1);
        beta.ShouldNotContain("172.30.10.");
        beta.ShouldNotContain("LAN_BIND");
    }

    private static Dictionary<string, string> Addresses(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;

    [GeneratedRegex("""const string (\w+) = @?"([^"]+)";""")]
    private static partial Regex ConstText();

    [GeneratedRegex(@"AppGuid\s+.\{\{([0-9A-F-]{36})\}")]
    private static partial Regex AppGuid();

    [GeneratedRegex(@"^ +(?:container_name|name): (tm-\S+)$", RegexOptions.Multiline)]
    private static partial Regex ServerName();

    [GeneratedRegex(@"^ +image: tindahanmate/", RegexOptions.Multiline)]
    private static partial Regex OwnImage();

    [GeneratedRegex(@"^ +ports:", RegexOptions.Multiline)]
    private static partial Regex PortsBlock();
}
