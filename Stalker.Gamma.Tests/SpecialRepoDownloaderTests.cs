using System.Formats.Tar;
using System.Net;
using System.Text;
using LibGit2Sharp;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.GammaInstallerServices.SpecialRepos;
using Stalker.Gamma.Models;
using Stalker.Gamma.Services;

namespace Stalker.Gamma.Tests;

/// <summary>
/// A missing special repo is extracted from its tar, then fetched from the remote the tar's repo
/// has, which here is a local upstream repo with a commit the tar doesn't have yet
/// </summary>
public class SpecialRepoDownloaderTests : IDisposable
{
    private const string Name = "Stalker_GAMMA";
    private const string GammaUrl = "https://github.com/Grokitach/Stalker_GAMMA";
    private static readonly string MirrorUrl = new StalkerGammaSettings().GitRepoMirrorUrl;
    private static readonly string ArchiveUrl = $"{MirrorUrl}/{Name}.git.tar";

    private readonly TempDir _dir = new();
    private readonly string _upstream;
    private readonly string _tarredCommit;
    private readonly string _latestCommit;
    private readonly byte[] _tar;
    private readonly List<string> _requests = [];

    private string RepoPath => _dir.Join("downloads", $"{Name}.git");
    private string TarPath => $"{RepoPath}.tar";

    public SpecialRepoDownloaderTests()
    {
        Directory.CreateDirectory(_dir.Join("downloads"));
        _upstream = _dir.Join("upstream.git");
        Repository.Init(_upstream, isBare: true);
        _tarredCommit = Commit(_upstream, "first");

        // the tar is a bare clone of upstream, so upstream is its origin
        var staging = _dir.Join("staging");
        Repository.Clone(
            _upstream,
            Path.Join(staging, $"{Name}.git"),
            new CloneOptions { IsBare = true }
        );
        _tar = CreateTar(staging);

        _latestCommit = Commit(_upstream, "second");
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Missing_repo_is_extracted_from_its_tar_and_fetched()
    {
        var downloader = CreateDownloader(_ => Ok(_tar));

        await downloader.DownloadAsync(Name, RepoPath, GammaUrl, (_, _) => { });

        Assert.Equal([ArchiveUrl], _requests);
        // fetched past the commit in the tar
        Assert.Equal(_latestCommit, GitService.GetCommitSha(RepoPath, "main"));
        Assert.False(File.Exists(TarPath));
        Assert.False(Directory.Exists($"{RepoPath}.extracting"));
    }

    [Fact]
    public async Task Existing_repo_is_only_fetched()
    {
        Repository.Clone(_upstream, RepoPath, new CloneOptions { IsBare = true });
        var third = Commit(_upstream, "third");
        var downloader = CreateDownloader(_ => throw new InvalidOperationException("downloaded"));

        await downloader.DownloadAsync(Name, RepoPath, GammaUrl, (_, _) => { });

        Assert.Empty(_requests);
        Assert.Equal(third, GitService.GetCommitSha(RepoPath, "main"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Folder_that_is_not_a_repo_is_replaced(bool useMirror)
    {
        // what a clone that crashed while creating the repo leaves behind
        Directory.CreateDirectory(Path.Join(RepoPath, "objects"));
        Directory.CreateDirectory(Path.Join(RepoPath, "refs"));
        var downloader = CreateDownloader(_ => Ok(_tar), useMirror);

        await downloader.DownloadAsync(
            Name,
            RepoPath,
            useMirror ? GammaUrl : _upstream,
            (_, _) => { }
        );

        Assert.Equal(_latestCommit, GitService.GetCommitSha(RepoPath, "main"));
        Assert.False(Directory.Exists($"{RepoPath}.cloning"));
    }

    [Fact]
    public async Task Missing_repo_is_cloned_past_a_killed_clone()
    {
        _dir.WriteFile(Path.Join("downloads", $"{Name}.git.cloning", "config"), "partial");
        var downloader = CreateDownloader(_ => throw new InvalidOperationException("downloaded"));

        await downloader.DownloadAsync(Name, RepoPath, _upstream, (_, _) => { });

        Assert.Equal(_latestCommit, GitService.GetCommitSha(RepoPath, "main"));
        Assert.False(Directory.Exists($"{RepoPath}.cloning"));
    }

    [Fact]
    public async Task Failed_clone_leaves_nothing_behind()
    {
        var downloader = CreateDownloader(_ => throw new InvalidOperationException("downloaded"));

        await Assert.ThrowsAsync<GitUtilityException>(() =>
            downloader.DownloadAsync(Name, RepoPath, _dir.Join("missing.git"), (_, _) => { })
        );

        Assert.False(Directory.Exists(RepoPath));
        Assert.False(Directory.Exists($"{RepoPath}.cloning"));
    }

    [Fact]
    public async Task Downloaded_tar_is_extracted_without_downloading_it_again()
    {
        // left by a run that was cancelled while it extracted
        await File.WriteAllBytesAsync(TarPath, _tar);
        var downloader = CreateDownloader(_ => throw new InvalidOperationException("downloaded"));

        await downloader.DownloadArchiveAsync(ArchiveUrl, RepoPath, (_, _) => { }, default);

        Assert.Empty(_requests);
        Assert.Equal(_tarredCommit, GitService.GetCommitSha(RepoPath, "main"));
        Assert.False(File.Exists(TarPath));
    }

    [Fact]
    public async Task Corrupt_tar_is_deleted_so_it_is_downloaded_again()
    {
        var downloader = CreateDownloader(_ => Ok(Encoding.UTF8.GetBytes("not a tar")));

        await Assert.ThrowsAnyAsync<Exception>(() =>
            downloader.DownloadArchiveAsync(ArchiveUrl, RepoPath, (_, _) => { }, default)
        );

        Assert.False(File.Exists(TarPath));
        Assert.False(Directory.Exists(RepoPath));
        Assert.False(Directory.Exists($"{RepoPath}.extracting"));
    }

    [Fact]
    public async Task Tar_without_the_repo_folder_leaves_nothing_behind()
    {
        var staging = _dir.Join("other");
        Directory.CreateDirectory(Path.Join(staging, "other.git"));
        await File.WriteAllBytesAsync(TarPath, CreateTar(staging));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SpecialRepoDownloader.ExtractArchiveAsync(TarPath, RepoPath, (_, _) => { }, default)
        );

        Assert.False(Directory.Exists(RepoPath));
        Assert.False(Directory.Exists($"{RepoPath}.extracting"));
    }

    [Fact]
    public async Task Extracting_reports_progress_up_to_complete()
    {
        await File.WriteAllBytesAsync(TarPath, _tar);
        List<double> progress = [];

        await SpecialRepoDownloader.ExtractArchiveAsync(
            TarPath,
            RepoPath,
            (type, pct) =>
            {
                Assert.Equal(GammaProgressType.Extract, type);
                progress.Add(pct);
            },
            default
        );

        Assert.Equal(1, progress[^1]);
    }

    [Theory]
    [InlineData("https://github.com/Grokitach/Stalker_GAMMA")]
    [InlineData("https://github.com/Grokitach/Stalker_GAMMA/")]
    [InlineData("https://github.com/Grokitach/Stalker_GAMMA.git")]
    [InlineData("https://github.com/grokitach/stalker_gamma")]
    public void Gamma_repo_url_uses_the_tar(string url)
    {
        Assert.Equal(ArchiveUrl, SpecialRepoDownloader.GetArchiveUrl(Name, url, MirrorUrl));
    }

    [Theory]
    // --use-git-repo-mirror wasn't passed
    [InlineData(null)]
    [InlineData("")]
    public void Gamma_repo_is_cloned_without_the_mirror(string? mirrorUrl)
    {
        Assert.Null(SpecialRepoDownloader.GetArchiveUrl(Name, GammaUrl, mirrorUrl));
    }

    [Fact]
    public void Mirror_url_may_end_with_a_slash()
    {
        Assert.Equal(
            ArchiveUrl,
            SpecialRepoDownloader.GetArchiveUrl(Name, GammaUrl, $"{MirrorUrl}/")
        );
    }

    [Theory]
    // a fork
    [InlineData("https://github.com/someone/Stalker_GAMMA")]
    // another of the special repos
    [InlineData("https://github.com/Grokitach/gamma_setup")]
    // a local folder
    [InlineData("/home/user/Stalker_GAMMA")]
    public void Other_repo_url_is_cloned_instead(string url)
    {
        Assert.Null(SpecialRepoDownloader.GetArchiveUrl(Name, url, MirrorUrl));
    }

    private SpecialRepoDownloader CreateDownloader(
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        bool useMirror = true
    ) =>
        new(
            new FakeHttpClientFactory(request =>
            {
                _requests.Add(request.RequestUri!.ToString());
                return respond(request);
            }),
            new GitService(),
            new GammaProgress(),
            new StalkerGammaSettings { UseGitRepoMirror = useMirror }
        );

    private static HttpResponseMessage Ok(byte[] content)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentLength = content.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
    }

    /// <summary>
    /// Tars the folders in <paramref name="dir"/>, like the hosted tars of the repo folders
    /// </summary>
    private byte[] CreateTar(string dir)
    {
        var path = _dir.Join($"{Guid.NewGuid():N}.tar");
        TarFile.CreateFromDirectory(dir, path, includeBaseDirectory: false);
        return File.ReadAllBytes(path);
    }

    /// <returns>The sha of a new commit on main in the bare repo at <paramref name="repoPath"/></returns>
    private static string Commit(string repoPath, string contents)
    {
        using var repo = new Repository(repoPath);
        var signature = new Signature("test", "test@example.com", DateTimeOffset.UnixEpoch);
        var tree = new TreeDefinition();
        tree.Add(
            "a.txt",
            repo.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes(contents))),
            Mode.NonExecutableFile
        );
        var parents = repo.Refs["refs/heads/main"] is { } main
            ? new[] { repo.Lookup<LibGit2Sharp.Commit>(main.TargetIdentifier) }
            : [];
        var commit = repo.ObjectDatabase.CreateCommit(
            signature,
            signature,
            contents,
            repo.ObjectDatabase.CreateTree(tree),
            parents,
            false
        );
        if (parents.Length == 0)
        {
            repo.Refs.Add("refs/heads/main", commit.Id);
            // a new repo's HEAD points at master, so a clone wouldn't check out main
            repo.Refs.Add("HEAD", "refs/heads/main", allowOverwrite: true);
        }
        else
        {
            repo.Refs.UpdateTarget("refs/heads/main", commit.Id.Sha);
        }
        return commit.Sha;
    }

    private sealed class FakeHttpClientFactory(
        Func<HttpRequestMessage, HttpResponseMessage> respond
    ) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(respond));

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken
            ) => Task.FromResult(respond(request));
        }
    }
}
