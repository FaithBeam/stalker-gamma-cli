using System.Net;
using System.Security.Cryptography;
using System.Text;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Models;
using Stalker.Gamma.ModOrganizer.DownloadModOrganizer;
using Stalker.Gamma.Services;

namespace Stalker.Gamma.Tests;

/// <summary>
/// The releases GAMMA uses are downloaded without asking GitHub's API where they are
/// </summary>
public class DownloadModOrganizerServiceTests : IDisposable
{
    private const string Archive = "mo2 archive";
    private const string OtherVersion = "v2.5.0";
    private const string OtherVersionApiUrl =
        "https://api.github.com/repos/ModOrganizer2/modorganizer/releases/tags/v2.5.0";

    private readonly TempDir _dir = new();
    private readonly List<string> _requests = [];

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("v2.4.4", "Mod.Organizer-2.4.4.7z")]
    [InlineData("v2.5.2", "Mod.Organizer-2.5.2.7z")]
    public async Task Known_release_is_downloaded_without_the_api(string version, string asset)
    {
        await DownloadAsync(version, _ => Ok(Archive));

        Assert.Equal(
            [$"https://github.com/ModOrganizer2/modorganizer/releases/download/{version}/{asset}"],
            _requests
        );
        Assert.Equal(Archive, File.ReadAllText(ArchivePath(version)));
    }

    [Theory]
    [InlineData("v2.4.4")]
    [InlineData("v2.5.2")]
    public async Task Cached_archive_needs_no_requests(string version)
    {
        File.WriteAllText(ArchivePath(version), Archive);

        await DownloadAsync(version, _ => throw new HttpRequestException("offline"));

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Corrupt_cached_archive_is_downloaded_again()
    {
        File.WriteAllText(ArchivePath("v2.5.2"), "truncated");

        await DownloadAsync("v2.5.2", _ => Ok(Archive));

        Assert.Single(_requests);
        Assert.Equal(Archive, File.ReadAllText(ArchivePath("v2.5.2")));
    }

    [Fact]
    public async Task Download_that_doesnt_match_its_md5_fails()
    {
        await Assert.ThrowsAsync<DownloadModOrganizerException>(() =>
            DownloadAsync("v2.5.2", _ => Ok("something else"))
        );

        Assert.False(File.Exists(ArchivePath("v2.5.2")));
    }

    [Fact]
    public async Task Other_release_is_looked_up_with_the_api()
    {
        const string assetUrl = "https://example.com/mo2.7z";

        await DownloadAsync(
            OtherVersion,
            request =>
                request.RequestUri!.AbsoluteUri == OtherVersionApiUrl
                    ? Ok(
                        $$"""
                        {
                          "name": "Version 2.5.0",
                          "assets": [
                            { "name": "Mod.Organizer-2.5.0.exe", "browser_download_url": "https://example.com/mo2.exe" },
                            { "name": "Mod.Organizer-2.5.0.7z", "browser_download_url": "{{assetUrl}}" }
                          ]
                        }
                        """
                    )
                    : Ok(Archive)
        );

        Assert.Equal([OtherVersionApiUrl, assetUrl], _requests);
        // where extracting looks for it, whatever the release is called
        Assert.Equal(Archive, File.ReadAllText(ArchivePath(OtherVersion)));
    }

    [Fact]
    public async Task Api_error_status_fails_the_download()
    {
        var e = await Assert.ThrowsAsync<DownloadModOrganizerException>(() =>
            DownloadAsync(
                OtherVersion,
                _ => new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent("""{ "message": "API rate limit exceeded" }"""),
                }
            )
        );

        Assert.Contains(OtherVersionApiUrl, e.Message);
        Assert.Contains("403", e.Message);
    }

    [Fact]
    public async Task Release_without_the_archive_fails_the_download()
    {
        var e = await Assert.ThrowsAsync<DownloadModOrganizerException>(() =>
            DownloadAsync(OtherVersion, _ => Ok("""{ "assets": [] }"""))
        );

        Assert.Contains("Mod.Organizer-2.5.0.7z", e.Message);
    }

    [Theory]
    [InlineData("v2.5.2", "https://github.com/ModOrganizer2/")]
    [InlineData(OtherVersion, OtherVersionApiUrl)]
    public async Task Timeout_names_mod_organizer_and_the_url(string version, string url)
    {
        var e = await Assert.ThrowsAsync<DownloadModOrganizerException>(() =>
            DownloadAsync(version, _ => throw new TimeoutException("timed out"))
        );

        Assert.Contains($"Mod Organizer {version}", e.Message);
        Assert.Contains(url, e.Message);
        Assert.Contains("timed out", e.Message);
    }

    [Fact]
    public async Task Cancelling_isnt_reported_as_a_failed_download()
    {
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DownloadAsync(
                "v2.5.2",
                _ =>
                {
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                },
                cts.Token
            )
        );
    }

    private string ArchivePath(string version) => _dir.Join($"ModOrganizer.{version}.7z");

    private Task DownloadAsync(
        string version,
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        CancellationToken cancellationToken = default
    )
    {
        var md5 = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(Archive)));
        return new DownloadModOrganizerService(
            new FakeHttpClientFactory(request =>
            {
                _requests.Add(request.RequestUri!.AbsoluteUri);
                return respond(request);
            }),
            new ArchiveService(),
            new GammaProgress(),
            new StalkerGammaSettings { ModOrganizer244Md5 = md5, ModOrganizer252Md5 = md5 }
        ).DownloadAsync(version, _dir.Path, _dir.Join("gamma"), cancellationToken);
    }

    private static HttpResponseMessage Ok(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private sealed class FakeHttpClientFactory(
        Func<HttpRequestMessage, HttpResponseMessage> respond
    ) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(respond));

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken
            )
            {
                await Task.Yield();
                return respond(request);
            }
        }
    }
}
