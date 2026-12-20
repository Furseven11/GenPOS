using System.Net;
using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Updates;
using UniversalPOS.Contracts.Updates;
using UniversalPOS.Infrastructure.Updates;

namespace UniversalPOS.Infrastructure.Tests.Updates;

public sealed class UpdateDownloaderTests : IDisposable
{
    private static readonly byte[] Payload = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("TindahanMate APK bytes ", 5000)));
    private static readonly string PayloadHash = Convert.ToHexStringLower(SHA256.HashData(Payload));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "upos-update-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class Stub(HttpStatusCode status, byte[] body) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Last = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    private HttpUpdatePackageDownloader Downloader(Stub stub) =>
        new(new HttpClient(stub), new UpdateFeedOptions { DownloadFolder = _folder });

    private static UpdateOffer Offer(string? sha = null, long? size = null) =>
        new("0.14.0", new Uri("https://pos.example.test/updates/TindahanMatePOS-0.14.0-android.apk"), sha ?? PayloadHash,
            size ?? Payload.Length, null, false);

    [Fact]
    public async Task Matching_file_is_saved_under_its_own_name()
    {
        var path = await Downloader(new Stub(HttpStatusCode.OK, Payload)).DownloadAsync(Offer());

        Path.GetFileName(path).ShouldBe("TindahanMatePOS-0.14.0-android.apk");
        (await File.ReadAllBytesAsync(path)).ShouldBe(Payload);
        File.Exists(path + ".part").ShouldBeFalse();
    }

    [Fact]
    public async Task Wrong_checksum_is_refused_and_nothing_is_left_behind()
    {
        await Should.ThrowAsync<UpdateIntegrityException>(() =>
            Downloader(new Stub(HttpStatusCode.OK, Payload)).DownloadAsync(Offer(sha: new string('0', 64))));

        Directory.GetFiles(_folder).ShouldBeEmpty();
    }

    [Fact]
    public async Task Larger_than_announced_is_refused()
    {
        await Should.ThrowAsync<UpdateIntegrityException>(() =>
            Downloader(new Stub(HttpStatusCode.OK, Payload)).DownloadAsync(Offer(size: 100)));

        Directory.GetFiles(_folder).ShouldBeEmpty();
    }

    [Fact]
    public async Task Server_error_is_reported()
    {
        await Should.ThrowAsync<HttpRequestException>(() => Downloader(new Stub(HttpStatusCode.NotFound, [])).DownloadAsync(Offer()));
    }

    [Fact]
    public async Task Earlier_verified_download_is_reused()
    {
        var stub = new Stub(HttpStatusCode.OK, Payload);
        var downloader = Downloader(stub);
        await downloader.DownloadAsync(Offer());
        await downloader.DownloadAsync(Offer());

        stub.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Feed_reads_the_manifest()
    {
        var json = $$"""
            { "schema": 1, "releases": { "android": { "version": "0.14.0", "file": "a.apk", "sha256": "{{PayloadHash}}", "size": 10 } } }
            """;
        var stub = new Stub(HttpStatusCode.OK, Encoding.UTF8.GetBytes(json));

        var response = await new HttpUpdateFeed(new HttpClient(stub)).GetManifestAsync(new Uri("https://pos.example.test/updates/manifest.json"));

        response.Status.ShouldBe(UpdateFeedStatus.Ok);
        response.Manifest!.Releases![UpdateManifest.Android].Version.ShouldBe("0.14.0");
        stub.Last!.Headers.CacheControl!.NoCache.ShouldBeTrue();
    }

    [Fact]
    public async Task Feed_reports_missing_manifest_and_bad_json()
    {
        var url = new Uri("https://pos.example.test/updates/manifest.json");

        (await new HttpUpdateFeed(new HttpClient(new Stub(HttpStatusCode.NotFound, []))).GetManifestAsync(url)).Status
            .ShouldBe(UpdateFeedStatus.Unreachable);
        (await new HttpUpdateFeed(new HttpClient(new Stub(HttpStatusCode.OK, "<html>"u8.ToArray()))).GetManifestAsync(url)).Status
            .ShouldBe(UpdateFeedStatus.Invalid);
    }
}
