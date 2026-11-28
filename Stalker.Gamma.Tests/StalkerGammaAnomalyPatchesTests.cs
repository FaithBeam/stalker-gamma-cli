using System.Text;
using LibGit2Sharp;
using Stalker.Gamma.GammaInstallerServices.SpecialRepos;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.Tests;

/// <summary>
/// anomaly check tells the files GAMMA replaces Anomaly's with from corrupt ones by their git blob ids
/// </summary>
public class StalkerGammaAnomalyPatchesTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _repoPath;
    private readonly string _old;
    private readonly string _new;

    public StalkerGammaAnomalyPatchesTests()
    {
        _repoPath = StalkerGammaRepo.GetRepoPath(_dir.Join("gamma"));
        Repository.Init(_repoPath, isBare: true);
        using var repo = new Repository(_repoPath);
        var signature = new Signature("test", "test@example.com", DateTimeOffset.UnixEpoch);
        Commit CommitFiles(string exe, params Commit[] parents)
        {
            var tree = new TreeDefinition();
            foreach (
                var (path, contents) in new[]
                {
                    ("G.A.M.M.A/modpack_patches/bin/AnomalyDX11.exe", exe),
                    ("G.A.M.M.A/modpack_patches/gamedata/configs/a.ltx", "config"),
                    ("G.A.M.M.A/modpack_addons/addon/file.txt", "addon"),
                }
            )
            {
                tree.Add(
                    path,
                    repo.ObjectDatabase.CreateBlob(
                        new MemoryStream(Encoding.UTF8.GetBytes(contents))
                    ),
                    Mode.NonExecutableFile
                );
            }
            return repo.ObjectDatabase.CreateCommit(
                signature,
                signature,
                exe,
                repo.ObjectDatabase.CreateTree(tree),
                parents,
                false
            );
        }
        var old = CommitFiles("old exe");
        var @new = CommitFiles("new exe", old);
        _old = old.Sha;
        _new = @new.Sha;
        // what a fetch leaves the installer's main branch at
        repo.Refs.Add("refs/remotes/origin/main", @new.Id);
    }

    public void Dispose() => _dir.Dispose();

    private async Task<string> BlobId(string contents) =>
        await HashUtils.GitBlobIdAsync(_dir.WriteFile(Guid.NewGuid().ToString("N"), contents));

    [Theory]
    // what git hash-object prints for them
    [InlineData("", "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391")]
    [InlineData("hello\n", "ce013625030ba8dba906f756967f9e9ca394464a")]
    public async Task Git_blob_id_matches_git(string contents, string expected)
    {
        Assert.Equal(expected, await BlobId(contents));
    }

    [Fact]
    public async Task Blob_ids_are_keyed_by_path_inside_the_folder()
    {
        var ids = GitService.GetBlobIds(_repoPath, _new, StalkerGammaRepo.AnomalyPatchesFolder)!;

        Assert.Equal(
            ["bin/AnomalyDX11.exe", "gamedata/configs/a.ltx"],
            ids.Keys.Order(StringComparer.Ordinal)
        );
        Assert.Equal(await BlobId("new exe"), ids["BIN/anomalydx11.EXE"]);
    }

    [Fact]
    public void Blob_ids_are_empty_without_the_folder_and_null_without_the_commit()
    {
        Assert.Empty(GitService.GetBlobIds(_repoPath, _new, "missing")!);
        Assert.Null(GitService.GetBlobIds(_repoPath, new string('0', 40), "G.A.M.M.A"));
    }

    [Fact]
    public async Task Installed_patches_are_from_the_branch_after_a_full_install()
    {
        var patches = StalkerGammaRepo.GetInstalledAnomalyPatches(_dir.Join("gamma"), "main")!;

        Assert.Equal(await BlobId("new exe"), patches["bin/AnomalyDX11.exe"]);
    }

    [Fact]
    public async Task Installed_patches_are_from_the_commit_update_apply_last_extracted()
    {
        // fetched since, but not applied
        File.WriteAllText(UpdateSpecialRepoRecord.GetAppliedCommitPath(_repoPath), _old);

        var patches = StalkerGammaRepo.GetInstalledAnomalyPatches(_dir.Join("gamma"), "main")!;

        Assert.Equal(await BlobId("old exe"), patches["bin/AnomalyDX11.exe"]);
    }

    [Fact]
    public void Installed_patches_are_null_without_the_repo()
    {
        Assert.Null(StalkerGammaRepo.GetInstalledAnomalyPatches(_dir.Join("other"), "main"));
    }
}
