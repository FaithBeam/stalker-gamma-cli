using System.Net;
using System.Security.Cryptography;
using System.Text;
using Stalker.Gamma.AnomalyEngines;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Services;

namespace Stalker.Gamma.Tests;

public class AnomalyEngineInstallerTests : IDisposable
{
    private const string Archive = "engine archive";
    private const string NextRayApi =
        "https://api.github.com/repos/Ozicom23/next-ray-engine/releases";

    private readonly TempDir _dir = new();
    private readonly List<string> _requests = [];

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("modded-exes", "themrdemonized/xray-monolith")]
    [InlineData("Next-Ray", "Ozicom23/next-ray-engine")]
    [InlineData("themrdemonized/xray-monolith", "themrdemonized/xray-monolith")]
    [InlineData("someone/fork-of-monolith", "someone/fork-of-monolith")]
    [InlineData("https://github.com/someone/fork.git", "someone/fork")]
    public void Parses_an_engine_by_id_or_repo(string value, string repo) =>
        Assert.Equal(repo, AnomalyEngine.Parse(value)?.Repo);

    [Theory]
    [InlineData("monolith")]
    [InlineData("a/b/c")]
    [InlineData("../etc")]
    [InlineData("someone/..")]
    public void Rejects_what_isnt_an_engine_or_repo(string value) =>
        Assert.Null(AnomalyEngine.Parse(value));

    [Fact]
    public void Label_doesnt_repeat_a_repo()
    {
        Assert.Equal("neXt-Ray (Ozicom23/next-ray-engine)", AnomalyEngine.NextRay.Label);
        Assert.Equal("someone/fork", AnomalyEngine.Parse("someone/fork")!.Label);
    }

    [Fact]
    public void Only_next_ray_moves_gamedata_aside()
    {
        Assert.Equal(["gamedata"], AnomalyEngine.NextRay.MoveAside);
        Assert.Empty(AnomalyEngine.ModdedExes.MoveAside);
    }

    [Theory]
    // Modded Exes since it only ships the multithreaded build
    [InlineData(
        "STALKER-Anomaly-modded-exes-MT_2026.12.19.zip",
        "STALKER-Anomaly-modded-exes-MT_2026.12.19.zip",
        "STALKER-Anomaly-modded-exes_DX10-AVX_mt_pdb.zip",
        "STALKER-Anomaly-modded-exes_DX11_mt_pdb.zip"
    )]
    // Modded Exes before that, with a test build of the multithreaded one
    [InlineData(
        "STALKER-Anomaly-modded-exes_2026.11.27.zip",
        "STALKER-Anomaly-modded-exes-MT-TEST_2026.11.27.zip",
        "STALKER-Anomaly-modded-exes_2026.11.27.zip",
        "STALKER-Anomaly-modded-exes_DX11-AVX_pdb.zip"
    )]
    [InlineData("neXt-Ray-0.3.0.zip", "neXt-Ray-0.3.0-pdb.zip", "neXt-Ray-0.3.0.zip")]
    // a test build is better than nothing
    [InlineData("engine-TEST.7z", "engine-TEST.7z", "engine_pdb.zip", "notes.txt")]
    public void Picks_the_archive_that_isnt_debug_symbols_or_a_test(
        string expected,
        params string[] assets
    ) => Assert.Equal(expected, AnomalyEngineInstaller.SelectAsset(Assets(assets), null, "r").Name);

    [Fact]
    public void Picks_the_named_archive()
    {
        var assets = Assets("neXt-Ray-0.3.0-pdb.zip", "neXt-Ray-0.3.0.zip");

        Assert.Equal(
            "neXt-Ray-0.3.0-pdb.zip",
            AnomalyEngineInstaller.SelectAsset(assets, "NEXT-RAY-0.3.0-PDB.ZIP", "r").Name
        );
        var e = Assert.Throws<AnomalyEngineException>(() =>
            AnomalyEngineInstaller.SelectAsset(assets, "other.zip", "r")
        );
        Assert.Contains("neXt-Ray-0.3.0.zip", e.Message);
    }

    [Fact]
    public void More_than_one_archive_asks_for_one()
    {
        var e = Assert.Throws<AnomalyEngineException>(() =>
            AnomalyEngineInstaller.SelectAsset(Assets("a.zip", "b.zip"), null, "r")
        );
        Assert.Contains("--asset", e.Message);
        Assert.Contains("a.zip, b.zip", e.Message);
    }

    [Fact]
    public void Release_without_an_archive_fails()
    {
        var e = Assert.Throws<AnomalyEngineException>(() =>
            AnomalyEngineInstaller.SelectAsset(Assets("x_pdb.zip", "readme.md"), null, "r")
        );
        Assert.Contains("no engine archive", e.Message);
    }

    [Fact]
    public async Task Latest_release_is_looked_up_without_a_tag()
    {
        var release = await CreateInstaller(_ =>
                Ok(
                    """
                    {
                      "tag_name": "v0.3.0",
                      "assets": [
                        { "name": "neXt-Ray-0.3.0-pdb.zip", "size": 9, "browser_download_url": "https://example.com/pdb.zip" },
                        { "name": "neXt-Ray-0.3.0.zip", "size": 14, "browser_download_url": "https://example.com/engine.zip", "digest": "sha256:ABC123" }
                      ]
                    }
                    """
                )
            )
            .GetReleaseAsync(AnomalyEngine.NextRay);

        Assert.Equal([$"{NextRayApi}/latest"], _requests);
        Assert.Equal(
            new AnomalyEngineRelease(
                AnomalyEngine.NextRay,
                "v0.3.0",
                "neXt-Ray-0.3.0.zip",
                "https://example.com/engine.zip",
                14,
                "abc123"
            ),
            release
        );
    }

    [Fact]
    public async Task Tag_without_a_v_is_tried_with_one()
    {
        var release = await CreateInstaller(request =>
                request.RequestUri!.AbsoluteUri.EndsWith("/v0.3.0")
                    ? Ok(
                        """{ "tag_name": "v0.3.0", "assets": [{ "name": "e.zip", "browser_download_url": "https://example.com/e.zip" }] }"""
                    )
                    : new HttpResponseMessage(HttpStatusCode.NotFound)
            )
            .GetReleaseAsync(AnomalyEngine.NextRay, "0.3.0");

        Assert.Equal([$"{NextRayApi}/tags/0.3.0", $"{NextRayApi}/tags/v0.3.0"], _requests);
        Assert.Equal("v0.3.0", release.Tag);
        Assert.Null(release.Sha256);
    }

    [Fact]
    public async Task Missing_release_names_it()
    {
        var e = await Assert.ThrowsAsync<AnomalyEngineException>(() =>
            CreateInstaller(_ => new HttpResponseMessage(HttpStatusCode.NotFound))
                .GetReleaseAsync(AnomalyEngine.ModdedExes, "2020.01.01")
        );

        Assert.Contains("no release 2020.01.01", e.Message);
    }

    [Fact]
    public async Task Repo_with_only_pre_releases_points_to_versions_and_tag()
    {
        var e = await Assert.ThrowsAsync<AnomalyEngineException>(() =>
            CreateInstaller(_ => new HttpResponseMessage(HttpStatusCode.NotFound))
                .GetReleaseAsync(AnomalyEngine.Parse("quark-engine-stalker/quark-engine")!)
        );

        Assert.Contains("only pre-releases", e.Message);
        Assert.Contains(
            "anomaly engine versions --engine quark-engine-stalker/quark-engine",
            e.Message
        );
        Assert.Contains("--tag", e.Message);
    }

    [Fact]
    public async Task Api_error_names_the_engine_and_url()
    {
        var e = await Assert.ThrowsAsync<AnomalyEngineException>(() =>
            CreateInstaller(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))
                .GetReleaseAsync(AnomalyEngine.NextRay)
        );

        Assert.Contains("neXt-Ray", e.Message);
        Assert.Contains($"{NextRayApi}/latest", e.Message);
        Assert.Contains("403", e.Message);
    }

    [Fact]
    public async Task Lists_releases_with_the_archive_each_would_install()
    {
        var versions = await CreateInstaller(_ =>
                Ok(
                    """
                    [
                      { "tag_name": "v0.4.0-beta", "prerelease": true, "published_at": "2026-12-20T00:00:00Z",
                        "assets": [{ "name": "neXt-Ray-0.4.0.zip", "browser_download_url": "https://example.com/4.zip" }] },
                      { "tag_name": "v0.3.1", "draft": true, "assets": [] },
                      { "tag_name": "v0.3.0", "name": "neXt-Ray 0.3.0 (GAMMA 0.9.5.1)", "published_at": "2026-12-17T18:03:07Z",
                        "assets": [
                          { "name": "neXt-Ray-0.3.0-pdb.zip", "browser_download_url": "https://example.com/pdb.zip" },
                          { "name": "neXt-Ray-0.3.0.zip", "browser_download_url": "https://example.com/3.zip" }
                        ] },
                      { "tag_name": "v0.2.0", "published_at": "2026-12-01T00:00:00Z",
                        "assets": [{ "name": "a.zip", "browser_download_url": "https://example.com/a.zip" },
                                   { "name": "b.zip", "browser_download_url": "https://example.com/b.zip" }] }
                    ]
                    """
                )
            )
            .ListReleasesAsync(AnomalyEngine.NextRay, 5);

        Assert.Equal([$"{NextRayApi}?per_page=5"], _requests);
        // the draft isn't listed
        Assert.Equal(["v0.4.0-beta", "v0.3.0", "v0.2.0"], versions.Select(x => x.Tag));
        // the newest that isn't a pre-release is what's installed without a tag
        Assert.Equal([false, true, false], versions.Select(x => x.Latest));
        Assert.True(versions[0].Prerelease);
        Assert.Equal("neXt-Ray 0.3.0 (GAMMA 0.9.5.1)", versions[1].Name);
        Assert.Equal("neXt-Ray-0.3.0.zip", versions[1].Asset);
        Assert.Null(versions[2].Asset);
        Assert.StartsWith("This release has more than one", versions[2].AssetError);
        Assert.Contains("--asset", versions[2].AssetError);
    }

    [Fact]
    public async Task Listing_a_repo_that_doesnt_exist_says_so()
    {
        var e = await Assert.ThrowsAsync<AnomalyEngineException>(() =>
            CreateInstaller(_ => new HttpResponseMessage(HttpStatusCode.NotFound))
                .ListReleasesAsync(AnomalyEngine.Parse("nobody/nothing")!)
        );

        Assert.Contains("nobody/nothing isn't a GitHub repo", e.Message);
    }

    [Fact]
    public async Task Downloads_into_the_cache_and_checks_the_sha256()
    {
        var release = Release(Sha256(Archive));

        var path = await CreateInstaller(_ => Ok(Archive)).DownloadAsync(release, _dir.Path);

        Assert.Equal(
            _dir.Join("engines", "Ozicom23_next-ray-engine", "v0.3.0", "neXt-Ray-0.3.0.zip"),
            path
        );
        Assert.Equal(Archive, File.ReadAllText(path));
        Assert.Equal([release.Url], _requests);
    }

    [Fact]
    public async Task Cached_archive_needs_no_requests()
    {
        var release = Release(Sha256(Archive));
        _dir.WriteFile(
            Path.GetRelativePath(
                _dir.Path,
                AnomalyEngineInstaller.GetArchivePath(_dir.Path, release)
            ),
            Archive
        );

        await CreateInstaller(_ => throw new HttpRequestException("offline"))
            .DownloadAsync(release, _dir.Path);

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Download_that_doesnt_match_its_sha256_fails()
    {
        var release = Release(Sha256("something else"));

        await Assert.ThrowsAsync<AnomalyEngineException>(() =>
            CreateInstaller(_ => Ok(Archive)).DownloadAsync(release, _dir.Path)
        );

        Assert.False(File.Exists(AnomalyEngineInstaller.GetArchivePath(_dir.Path, release)));
    }

    private static AnomalyEngineRelease Release(string? sha256) =>
        new(
            AnomalyEngine.NextRay,
            "v0.3.0",
            "neXt-Ray-0.3.0.zip",
            "https://example.com/engine.zip",
            Encoding.UTF8.GetByteCount(Archive),
            sha256
        );

    private static string Sha256(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static List<GitHubReleaseAsset> Assets(params string[] names) =>
        names
            .Select(x => new GitHubReleaseAsset
            {
                Name = x,
                BrowserDownloadUrl = $"https://example.com/{x}",
            })
            .ToList();

    private AnomalyEngineInstaller CreateInstaller(
        Func<HttpRequestMessage, HttpResponseMessage> respond
    ) =>
        new(
            new FakeHttpClientFactory(request =>
            {
                _requests.Add(request.RequestUri!.AbsoluteUri);
                return respond(request);
            }),
            new ArchiveService(),
            new GammaProgress()
        );

    private static HttpResponseMessage Ok(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content) };
}
