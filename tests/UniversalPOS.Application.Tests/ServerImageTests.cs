using System.Xml.Linq;

namespace UniversalPOS.Application.Tests;

/// <summary>
/// The server builds each website from only the files its Dockerfile copies. A file shared by a link in the project but not
/// copied stops the owner's update (it happened in Sprint 17), and nothing else notices: every other build sees the whole repository.
/// </summary>
public class ServerImageTests
{
    [Theory]
    [InlineData("api", "src/Servers/UniversalPOS.Cloud.Api")]
    [InlineData("portal", "src/Clients/UniversalPOS.Admin")]
    [InlineData("provider", "src/Clients/UniversalPOS.Provider")]
    public void Every_file_a_project_borrows_is_copied_into_its_image(string image, string project)
    {
        var root = ComplianceGuardTests.FindRepoRoot();
        var copied = File.ReadLines(Path.Combine(root, "deployment", "cloud", image + ".Dockerfile"))
            .Where(l => l.StartsWith("COPY ", StringComparison.Ordinal) && !l.Contains("--from", StringComparison.Ordinal))
            .SelectMany(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..^1]).ToList();
        var folder = Path.Combine(root, project);
        var borrowed = XDocument.Load(Directory.GetFiles(folder, "*.csproj").Single()).Descendants()
            .Where(e => e.Name.LocalName is "Compile" or "ProjectReference").Select(e => (string?)e.Attribute("Include")).OfType<string>()
            .Select(i => Path.GetRelativePath(root, Path.GetFullPath(Path.Combine(folder, i))).Replace('\\', '/')).ToList();

        borrowed.ShouldNotBeEmpty();
        borrowed.Where(f => !copied.Any(c => c == f || (c.EndsWith('/') && f.StartsWith(c, StringComparison.Ordinal)))).ShouldBeEmpty();
    }

    /// <summary>
    /// install.sh downloads with umask 077, so changed files are private to the server's user and publish keeps that. Without this
    /// step the website can't read its own settings and pictures (it stopped the update of Dec 25, 2026).
    /// </summary>
    [Theory]
    [InlineData("api")]
    [InlineData("portal")]
    [InlineData("provider")]
    public void The_website_may_read_every_file_in_its_image(string image)
    {
        var lines = File.ReadAllLines(Path.Combine(ComplianceGuardTests.FindRepoRoot(), "deployment", "cloud", image + ".Dockerfile"));

        lines.Single(l => l.StartsWith("RUN dotnet publish ", StringComparison.Ordinal)).ShouldEndWith("-o /app -p:UseAppHost=false && chmod -R a+rX /app");
    }

    /// <summary>The provider portal manages every client. On the office network it may answer encrypted only, and never through the tunnel.</summary>
    [Fact]
    public void The_provider_portal_leaves_the_server_only_encrypted()
    {
        var cloud = Path.Combine(ComplianceGuardTests.FindRepoRoot(), "deployment", "cloud");
        string[] Ports(string file) => File.ReadLines(Path.Combine(cloud, file)).Select(l => l.Trim())
            .Where(l => l.StartsWith("- \"", StringComparison.Ordinal) && (l.Contains(":5084:", StringComparison.Ordinal) || l.Contains(":5443:", StringComparison.Ordinal))).ToArray();

        Ports("docker-compose.yml").ShouldBe(["- \"127.0.0.1:5084:8080\""]);
        Ports("docker-compose.provider-lan.yml").ShouldBe(["- \"${LAN_BIND:?set LAN_BIND in .env}:5443:8443\""]);
        var lan = File.ReadAllText(Path.Combine(cloud, "docker-compose.provider-lan.yml"));
        lan.ShouldContain("Kestrel__Endpoints__Lan__Url: \"https://+:8443\"");
        lan.ShouldNotContain("networks:");
        File.ReadAllText(Path.Combine(cloud, "edge", "Caddyfile")).ShouldNotContain("tm-provider");
    }

    [Fact]
    public void An_update_keeps_the_provider_portal_open_for_the_chosen_pcs()
    {
        var install = File.ReadAllText(Path.Combine(ComplianceGuardTests.FindRepoRoot(), "deployment", "cloud", "scripts", "install.sh"));

        install.ShouldContain("docker-compose.provider-lan.yml");
        install.ShouldContain("tm-provider-lan.sh\" cert");
    }
}
