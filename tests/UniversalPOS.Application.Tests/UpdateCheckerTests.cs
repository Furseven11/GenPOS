using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Updates;
using UniversalPOS.Contracts.Updates;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Tests;

public sealed class UpdateCheckerTests
{
    private static readonly Uri Manifest = new("https://pos.example.test/updates/manifest.json");
    private static readonly string Hash = new('a', 64);

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 15, 5, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeFeed(UpdateFeedResponse response) : IUpdateFeed
    {
        public Uri? Requested { get; private set; }

        public Task<UpdateFeedResponse> GetManifestAsync(Uri manifestUrl, CancellationToken cancellationToken = default)
        {
            Requested = manifestUrl;
            return Task.FromResult(response);
        }
    }

    private static UpdateFeedResponse With(params (string Platform, UpdateRelease Release)[] releases) =>
        new(UpdateFeedStatus.Ok, new UpdateManifest(1, releases.ToDictionary(r => r.Platform, r => r.Release)));

    private static UpdateRelease Release(string version, string file = "TindahanMatePOS-0.14.0-android.apk", string? min = null, string? sha = null) =>
        new(version, file, sha ?? Hash, 1234, min, "Fixes");

    private static UpdateChecker Checker(UpdateFeedResponse response, Uri? url = null, bool allowHttp = false) =>
        new(new FakeFeed(response), new UpdateFeedOptions { ManifestUrl = url ?? Manifest, AllowHttp = allowHttp }, new FixedClock());

    [Fact]
    public async Task Newer_release_is_offered_with_its_file_resolved_next_to_the_manifest()
    {
        var result = await Checker(With((UpdateManifest.Android, Release("0.14.0")))).CheckAsync(DevicePlatform.Android, "0.13.0");

        result.State.ShouldBe(UpdateCheckState.Available);
        result.Offer.ShouldNotBeNull();
        result.Offer.Version.ShouldBe("0.14.0");
        result.Offer.Download.ShouldBe(new Uri("https://pos.example.test/updates/TindahanMatePOS-0.14.0-android.apk"));
        result.Offer.Sha256.ShouldBe(Hash);
        result.Offer.Required.ShouldBeFalse();
    }

    [Theory]
    [InlineData("0.13.0")]
    [InlineData("0.12.9")]
    public async Task Same_or_older_release_is_never_offered(string published)
    {
        var result = await Checker(With((UpdateManifest.Android, Release(published)))).CheckAsync(DevicePlatform.Android, "0.13.0");

        result.State.ShouldBe(UpdateCheckState.UpToDate);
        result.Offer.ShouldBeNull();
    }

    [Fact]
    public async Task Windows_four_part_version_is_compared_as_X_Y_Z()
    {
        var checker = Checker(With((UpdateManifest.Windows, Release("0.13.0", "setup.exe"))));

        (await checker.CheckAsync(DevicePlatform.Windows, "0.13.0.0")).State.ShouldBe(UpdateCheckState.UpToDate);
        (await checker.CheckAsync(DevicePlatform.Windows, "0.12.0.0")).State.ShouldBe(UpdateCheckState.Available);
    }

    [Fact]
    public async Task Each_platform_reads_only_its_own_release()
    {
        var result = await Checker(With((UpdateManifest.Windows, Release("9.0.0", "setup.exe")))).CheckAsync(DevicePlatform.Android, "0.13.0");

        result.State.ShouldBe(UpdateCheckState.UpToDate);
    }

    [Fact]
    public async Task Device_older_than_the_minimum_version_gets_a_required_update()
    {
        var result = await Checker(With((UpdateManifest.Android, Release("0.15.0", min: "0.14.0")))).CheckAsync(DevicePlatform.Android, "0.13.0");

        result.Offer.ShouldNotBeNull();
        result.Offer.Required.ShouldBeTrue();
    }

    [Theory]
    [InlineData("http://pos.example.test/updates/app.apk")]
    [InlineData("ftp://pos.example.test/app.apk")]
    public async Task Release_file_must_be_https(string file)
    {
        var result = await Checker(With((UpdateManifest.Android, Release("0.14.0", file)))).CheckAsync(DevicePlatform.Android, "0.13.0");

        result.State.ShouldBe(UpdateCheckState.Invalid);
    }

    [Fact]
    public async Task Http_manifest_is_refused_unless_allowed_for_debug()
    {
        var url = new Uri("http://192.168.1.10:8080/manifest.json");
        var feed = With((UpdateManifest.Android, Release("0.14.0", "app.apk")));

        (await Checker(feed, url).CheckAsync(DevicePlatform.Android, "0.13.0")).State.ShouldBe(UpdateCheckState.Invalid);
        (await Checker(feed, url, allowHttp: true).CheckAsync(DevicePlatform.Android, "0.13.0")).State.ShouldBe(UpdateCheckState.Available);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public async Task Release_without_a_valid_sha256_is_refused(string sha)
    {
        var result = await Checker(With((UpdateManifest.Android, Release("0.14.0", sha: sha)))).CheckAsync(DevicePlatform.Android, "0.13.0");

        result.State.ShouldBe(UpdateCheckState.Invalid);
    }

    [Fact]
    public async Task Unknown_manifest_schema_is_invalid()
    {
        var feed = new UpdateFeedResponse(UpdateFeedStatus.Ok, new UpdateManifest(2, null));

        (await Checker(feed).CheckAsync(DevicePlatform.Android, "0.13.0")).State.ShouldBe(UpdateCheckState.Invalid);
    }

    [Fact]
    public async Task Offline_is_reported_as_unreachable()
    {
        var feed = new UpdateFeedResponse(UpdateFeedStatus.Unreachable, null, "HttpRequestException");

        (await Checker(feed).CheckAsync(DevicePlatform.Android, "0.13.0")).State.ShouldBe(UpdateCheckState.Unreachable);
    }

    [Fact]
    public async Task No_update_address_turns_the_check_off()
    {
        var checker = new UpdateChecker(new FakeFeed(With()), new UpdateFeedOptions(), new FixedClock());

        (await checker.CheckAsync(DevicePlatform.Android, "0.13.0")).State.ShouldBe(UpdateCheckState.NotConfigured);
    }

    [Theory]
    [InlineData("0.13.0", 0, 13, 0)]
    [InlineData("0.13.0.0", 0, 13, 0)]
    [InlineData("v1.2", 1, 2, 0)]
    [InlineData("1.2.3-beta", 1, 2, 3)]
    public void App_versions_parse_as_X_Y_Z(string text, int major, int minor, int patch)
    {
        AppVersion.TryParse(text, out var v).ShouldBeTrue();
        v.ShouldBe(new Version(major, minor, patch));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.2.3.4.5")]
    public void Bad_versions_do_not_parse(string text) => AppVersion.TryParse(text, out _).ShouldBeFalse();
}
