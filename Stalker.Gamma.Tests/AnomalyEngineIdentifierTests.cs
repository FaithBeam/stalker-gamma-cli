using System.IO.Compression;
using System.Net;
using Stalker.Gamma.AnomalyEngines;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Services;

namespace Stalker.Gamma.Tests;

/// <summary>
/// The installed exes are matched with the releases' zips by the list of files at a zip's end
/// </summary>
public class AnomalyEngineIdentifierTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Dictionary<string, byte[]> _archives = [];
    private readonly List<string> _requests = [];

    private string Anomaly => _dir.Join("anomaly");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Finds_the_release_the_exes_are_from()
    {
        _dir.WriteFile("anomaly/bin/AnomalyDX11.exe", "dx11 v2");
        _dir.WriteFile("anomaly/bin/AnomalyDX11AVX.exe", "avx v2");
        _dir.WriteFile("anomaly/bin/VerifiedDX11.exe", "not the engine's");

        var result = await IdentifyAsync(
            // the same sizes, so only the contents differ
            Version("3", ("bin/AnomalyDX11.exe", "dx11 v3"), ("bin/AnomalyDX11AVX.exe", "avx v3")),
            // DX9 was deleted, and the separators are Windows'
            Version(
                "2",
                ("bin\\AnomalyDX11.exe", "dx11 v2"),
                ("bin\\AnomalyDX11AVX.exe", "avx v2"),
                ("bin\\AnomalyDX9.exe", "dx9 v2")
            ),
            Version("1", ("bin/AnomalyDX11.exe", "dx11 v1"))
        );

        Assert.Empty(result.Failed);
        Assert.Equal("2", result.Installed?.Tag);
        Assert.Equal("modded-exes", result.Installed?.Engine);
        Assert.Null(result.Installed?.InstalledAt);
        // it stops at the match
        Assert.Equal(["https://example.com/3.zip", "https://example.com/2.zip"], _requests);

        await result.Installed!.WriteAsync(Anomaly);
        Assert.Equal("2", (await InstalledAnomalyEngine.ReadAsync(Anomaly))?.Tag);
    }

    [Fact]
    public async Task One_different_exe_is_only_the_closest()
    {
        _dir.WriteFile("anomaly/bin/AnomalyDX11.exe", "dx11 v1");
        _dir.WriteFile("anomaly/bin/AnomalyDX11AVX.exe", "avx v2");

        var result = await IdentifyAsync(
            Version("1", ("bin/AnomalyDX11.exe", "dx11 v1"), ("bin/AnomalyDX11AVX.exe", "avx v1")),
            Version("0", ("bin/other.exe", "other"))
        );

        Assert.Null(result.Installed);
        Assert.Equal("1", result.Closest?.Archive.Tag);
        Assert.Equal(["AnomalyDX11.exe"], result.Closest?.Same);
        Assert.Equal(["AnomalyDX11AVX.exe"], result.Closest?.Different);
        Assert.Empty(result.Failed);
    }

    [Fact]
    public async Task Archive_that_cant_be_checked_doesnt_stop_the_rest()
    {
        _dir.WriteFile("anomaly/bin/AnomalyDX11.exe", "dx11 v1");
        var missing = Version("2", ("bin/AnomalyDX11.exe", "dx11 v2"));
        _archives.Remove("https://example.com/2.zip");

        var result = await IdentifyAsync(
            missing,
            Version("1", ("bin/AnomalyDX11.exe", "dx11 v1"))
        );

        Assert.Equal("1", result.Installed?.Tag);
        Assert.Equal("2", Assert.Single(result.Failed).Archive.Tag);
    }

    private AnomalyEngineVersion Version(string tag, params (string Path, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            // bigger than what's downloaded of it
            using (
                var padding = zip.CreateEntry("db/padding.db0", CompressionLevel.NoCompression)
                    .Open()
            )
            {
                padding.Write(new byte[2 * 1024 * 1024]);
            }
            foreach (var (path, content) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(content);
            }
        }
        var url = $"https://example.com/{tag}.zip";
        _archives[url] = stream.ToArray();
        return new AnomalyEngineVersion(tag, null, null, false, false, $"{tag}.zip", null)
        {
            Archives =
            [
                new AnomalyEngineRelease(
                    AnomalyEngine.ModdedExes,
                    tag,
                    $"{tag}.zip",
                    url,
                    stream.Length,
                    null
                ),
            ],
        };
    }

    private Task<AnomalyEngineIdentifyResult> IdentifyAsync(params AnomalyEngineVersion[] versions)
    {
        var hcf = new FakeHttpClientFactory(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            _requests.Add(url);
            if (!_archives.TryGetValue(url, out var archive))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            var range = Assert.Single(request.Headers.Range!.Ranges);
            Assert.True(range.From > 0);
            return new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(
                    archive[(int)range.From!.Value..((int)range.To!.Value + 1)]
                ),
            };
        });
        var archiveService = new ArchiveService();
        return new AnomalyEngineIdentifier(
            hcf,
            new AnomalyEngineInstaller(hcf, archiveService, new GammaProgress()),
            archiveService
        ).IdentifyAsync(versions, Anomaly, _dir.Join("cache"));
    }
}
