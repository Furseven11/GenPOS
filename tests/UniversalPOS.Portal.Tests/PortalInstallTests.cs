using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using UniversalPOS.Admin.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>The "Install the app" page and its files.</summary>
[Collection(PortalCollection.Name)]
public sealed class PortalInstallTests(PortalFactory factory) : IDisposable
{
    private const string Apk = "TindahanMatePOS-0.27.0-android.apk";
    private const string Setup = "TindahanMatePOS-Setup-0.27.0-win-x64.exe";

    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public async Task Owner_gets_both_installers_from_the_page()
    {
        Release();
        await using var portal = Portal();
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = Client(portal);
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"),
            new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"),
            new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) });

        (await client.GetStringAsync("/")).ShouldContain("href=\"install\"");
        var page = await client.GetStringAsync("/install");
        page.ShouldContain($"href=\"/updates/{Apk}\"");
        page.ShouldContain($"href=\"/updates/{Setup}\"");
        page.ShouldContain("0.27.0");
        page.ShouldContain("QR code of the Android download");

        // Before a release is copied to the server the page says so instead of giving a dead link.
        File.Delete(Path.Combine(_folder, Setup));
        page = await client.GetStringAsync("/install");
        page.ShouldContain("The Windows installer is not on the server yet.");
        page.ShouldContain($"href=\"/updates/{Apk}\"");
    }

    [Fact]
    public async Task Page_needs_sign_in_and_only_current_installers_are_given_out()
    {
        Release();
        await File.WriteAllTextAsync(Path.Combine(_folder, "old.apk"), "old");
        await using var portal = Portal();
        var client = Client(portal);
        (await client.GetAsync("/install")).Headers.Location!.ToString().ShouldContain("/login");

        // The files are public, as they are on the internet: a phone that scanned the code is not signed in.
        var file = await client.GetAsync("/updates/" + Apk);
        file.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.Content.Headers.ContentType!.MediaType.ShouldBe("application/vnd.android.package-archive");
        file.Content.Headers.ContentDisposition!.FileName.ShouldBe(Apk);
        (await file.Content.ReadAsStringAsync()).ShouldBe("apk");

        foreach (var other in new[] { "old.apk", "manifest.json", "..%2Fsecret.apk", "%2Fetc%2Fpasswd" })
        {
            (await client.GetAsync("/updates/" + other)).StatusCode.ShouldBe(HttpStatusCode.NotFound, other);
        }
    }

    [Theory]
    [InlineData("""{"schema":1,"releases":{"android":{"version":"1.0.0","file":"a.apk","sha256":"0","size":99}}}""")] // still being copied
    [InlineData("""{"schema":1,"releases":{"android":{"version":"1.0.0","sha256":"0","size":3}}}""")]
    [InlineData("""{"schema":1,"releases":{"android":null}}""")]
    [InlineData("""{"schema":1}""")]
    [InlineData("null")]
    [InlineData("{")]
    public async Task Incomplete_releases_are_not_offered(string manifest)
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "a.apk"), "apk");
        await File.WriteAllTextAsync(Path.Combine(_folder, "manifest.json"), manifest);
        (await new AppDownloads(new ConfigurationManager { ["Portal:UpdatesPath"] = _folder }).ReadAsync()).ShouldBeEmpty();
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private void Release()
    {
        File.WriteAllText(Path.Combine(_folder, Apk), "apk");
        File.WriteAllText(Path.Combine(_folder, Setup), "setup");
        File.WriteAllText(Path.Combine(_folder, "manifest.json"), $$"""
            {"schema":1,"releases":{
             "android":{"version":"0.27.0","file":"{{Apk}}","sha256":"aa","size":3,"minVersion":null,"notes":"One place per business","publishedAt":"2026-12-23T08:00:00Z"},
             "windows":{"version":"0.27.0","file":"{{Setup}}","sha256":"bb","size":5,"minVersion":null,"notes":null,"publishedAt":"2026-12-23T08:00:00Z"} } }
            """);
    }

    private WebApplicationFactory<Program> Portal() => factory.WithWebHostBuilder(b => b.UseSetting("Portal:UpdatesPath", _folder));

    private static HttpClient Client(WebApplicationFactory<Program> portal) =>
        portal.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
}
