using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Stalker.Gamma.Extensions;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.ModDb.Services;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.Tests;

/// <summary>
/// anomaly install and full-install get Anomaly's archive into the cache with
/// <see cref="AnomalyInstaller.DownloadAsync"/>
/// </summary>
public sealed class AnomalyInstallerTests : IDisposable
{
    private const string MirrorUrl = "https://example.invalid/anomaly.7z";
    private static readonly byte[] MirrorArchive = Encoding.UTF8.GetBytes("the mirror's archive");

    private readonly TempDir _dir = new();
    private readonly ServiceProvider _services = new ServiceCollection()
        .RegisterCoreGammaServices()
        .BuildServiceProvider();
    private readonly GammaProgress _progress = new();
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly List<GammaProgressType> _operations = [];
    private readonly List<string> _warnings = [];

    public AnomalyInstallerTests()
    {
        _progress.ProgressChanged += (_, e) => _operations.Add(e.ProgressType);
        _progress.Warning += (_, e) => _warnings.Add(e.Message);
    }

    public void Dispose()
    {
        _services.Dispose();
        _dir.Dispose();
    }

    private string Cache => _dir.Join("new", "cache");
    private string MirrorPath => Path.Join(Cache, "Anomaly-1.5.3-Full.mt-mx5.7z");
    private string ModDbPath => Path.Join(Cache, "Anomaly-1.5.3-Full.2.7z");

    private AnomalyInstaller Installer() =>
        new TestInstaller(
            _progress,
            Cache,
            _dir.Join("anomaly"),
            _services.GetRequiredService<ModDbService>(),
            _services.GetRequiredService<ArchiveService>(),
            new ClientFactory(
                new HttpClient(
                    new Handler(request =>
                    {
                        _requests.Add(request);
                        var body = new ByteArrayContent(MirrorArchive);
                        body.Headers.ContentLength = MirrorArchive.Length;
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
                    })
                )
            )
        );

    [Fact]
    public async Task Mirror_downloads_into_a_cache_folder_that_doesnt_exist_yet()
    {
        await Installer().DownloadAsync();

        Assert.Equal(MirrorArchive, await File.ReadAllBytesAsync(MirrorPath));
        Assert.Single(_requests);
        Assert.Empty(_warnings);
    }

    [Fact]
    public async Task Corrupt_moddb_archive_is_deleted_when_the_mirror_replaces_it()
    {
        Directory.CreateDirectory(Cache);
        await File.WriteAllTextAsync(ModDbPath, "cut short");

        await Installer().DownloadAsync();

        Assert.False(File.Exists(ModDbPath));
        Assert.True(File.Exists(MirrorPath));
    }

    [Fact]
    public async Task Verified_archive_isnt_hashed_again_until_it_changes()
    {
        await Installer().DownloadAsync();
        _operations.Clear();

        await Installer().DownloadAsync();

        Assert.DoesNotContain(GammaProgressType.CheckMd5, _operations);
        Assert.Single(_requests);

        File.SetLastWriteTimeUtc(MirrorPath, DateTime.UtcNow.AddMinutes(-5));
        await Installer().DownloadAsync();

        // hashed again, and still matches, so it isn't downloaded
        Assert.Contains(GammaProgressType.CheckMd5, _operations);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task Archive_whose_size_changed_is_hashed_and_downloaded_again()
    {
        await Installer().DownloadAsync();
        // e.g. cut short, keeping its modified time
        var modified = File.GetLastWriteTimeUtc(MirrorPath);
        await File.WriteAllBytesAsync(MirrorPath, MirrorArchive[..^1]);
        File.SetLastWriteTimeUtc(MirrorPath, modified);

        await Installer().DownloadAsync();

        Assert.Equal(2, _requests.Count);
        Assert.Equal(MirrorArchive, await File.ReadAllBytesAsync(MirrorPath));
    }

    /// <summary>
    /// Anomaly's real archives' MD5s are swapped for the fixture's
    /// </summary>
    private sealed class TestInstaller : AnomalyInstaller
    {
        public TestInstaller(
            GammaProgress progress,
            string cache,
            string anomaly,
            ModDbService modDbService,
            ArchiveService archiveService,
            IHttpClientFactory hcf
        )
            : base(progress, cache, anomaly, modDbService, archiveService, hcf, MirrorUrl)
        {
            StalkerAnomalyMirrorMd5 = Convert.ToHexStringLower(MD5.HashData(MirrorArchive));
            // nothing matches it, so the ModDB archive is never valid
            StalkerAnomalyMd5 = new string('0', 32);
        }
    }

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond(request));
    }
}

public class DiskSpaceTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Free_space_is_found_for_a_folder_that_doesnt_exist_yet()
    {
        Assert.True(DiskSpace.GetFreeBytes(_dir.Join("not", "made", "yet")) > 0);
    }

    [Fact]
    public void Ensure_fails_when_it_wouldnt_fit()
    {
        DiskSpace.Ensure(_dir.Path, 1, "a byte");

        var e = Assert.Throws<NotEnoughDiskSpaceException>(() =>
            DiskSpace.Ensure(_dir.Path, long.MaxValue, "everything")
        );
        Assert.StartsWith($"Not enough free space for everything in {_dir.Path}: ", e.Message);
    }
}
