using System.Formats.Tar;
using System.Text;
using LibGit2Sharp;
using stalker_gamma_cli.Utilities;

namespace stalker_gamma_cli.Tests;

public class OfflineBackupUtilityTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Cache => _dir.Join("cache");
    private string ModPackMakerList => _dir.Join("profile", "modpack_maker_list.txt");
    private string ModList => _dir.Join("profile", "modlist.txt");

    [Theory]
    [InlineData("# **GAMMA 0.9.5**\n\n## General description of the update", "0.9.5")]
    [InlineData(
        "# **S.T.A.L.K.E.R. G.A.M.M.A. 0.9.4 Patch Notes**\n\n## **Engine update**",
        "0.9.4"
    )]
    [InlineData("# GAMMA v0.9.3.1\r\n", "0.9.3.1")]
    [InlineData("# GAMMA 1.0b.\n", "1.0b")]
    // a version further down is from an older patch
    [InlineData("Intro text 0.1.0\n# **GAMMA 0.9.5**\n## Changes from 0.9.4", "0.9.5")]
    public void Parses_the_version_from_the_first_heading_that_has_one(
        string patchNotes,
        string version
    ) => Assert.Equal(version, OfflineBackupUtility.ParseGammaVersion(patchNotes));

    [Theory]
    [InlineData("# **GAMMA**\n\nNo version 0.9.5 in a heading")]
    [InlineData("")]
    public void No_version_without_one_in_a_heading(string patchNotes) =>
        Assert.Null(OfflineBackupUtility.ParseGammaVersion(patchNotes));

    [Fact]
    public void Reads_the_version_from_the_cached_stalker_gamma_repo()
    {
        WriteStalkerGammaRepo(("Patchnotes.md", "# **GAMMA 0.9.5**\n"));

        Assert.Equal("0.9.5", OfflineBackupUtility.GetGammaVersion(Cache, "main"));
    }

    [Fact]
    public void No_version_when_the_repo_has_no_patch_notes()
    {
        WriteStalkerGammaRepo(("README.md", "# GAMMA 0.9.5"));

        Assert.Null(OfflineBackupUtility.GetGammaVersion(Cache, "main"));
    }

    [Fact]
    public void The_file_name_has_the_version_and_date()
    {
        var date = new DateTime(2026, 12, 9);

        Assert.Equal(
            "stalker-gamma-0.9.5-cache.2026-12-09.tar",
            OfflineBackupUtility.GetFileName("0.9.5", date)
        );
        // the wiki's name
        Assert.Equal(
            "stalker-gamma-cache.2026-12-09.tar",
            OfflineBackupUtility.GetFileName(null, date)
        );
    }

    [Fact]
    public void Output_is_a_folder_or_the_backups_path()
    {
        Directory.CreateDirectory(_dir.Join("backups"));

        Assert.Equal(
            Path.GetFullPath("backup.tar"),
            OfflineBackupUtility.ResolveOutputPath(null, "backup.tar")
        );
        Assert.Equal(
            _dir.Join("backups", "backup.tar"),
            OfflineBackupUtility.ResolveOutputPath(_dir.Join("backups"), "backup.tar")
        );
        Assert.Equal(
            _dir.Join("new", "backup.tar"),
            OfflineBackupUtility.ResolveOutputPath(_dir.Join("new") + "/", "backup.tar")
        );
        Assert.Equal(
            _dir.Join("mine.tar"),
            OfflineBackupUtility.ResolveOutputPath(_dir.Join("mine.tar"), "backup.tar")
        );
    }

    [Fact]
    public async Task Backup_holds_the_cache_folder_and_the_lists_like_the_wikis_tar_command()
    {
        WriteBackupSources();
        var output = _dir.Join("backup.tar");
        var progress = new List<double>();

        var result = await OfflineBackupUtility.CreateAsync(
            Cache,
            ModPackMakerList,
            ModList,
            output,
            progress.Add,
            default
        );

        Assert.Equal(output, result.Path);
        Assert.Equal(5, result.Files);
        Assert.Equal(1.0, progress[^1]);
        Assert.Single(progress, x => x >= 1);
        Assert.False(File.Exists($"{output}.partial"));
        var entries = ReadTar(output);
        Assert.Equal(
            [
                "cache/",
                "cache/.hidden",
                "cache/addon.zip",
                "cache/empty/",
                "cache/sub/",
                "cache/sub/nested.7z",
                "modlist.txt",
                "modpack_maker_list.txt",
            ],
            entries.Keys.Order(StringComparer.Ordinal)
        );
        Assert.Equal("addon", entries["cache/addon.zip"].Contents);
        Assert.Equal("nested", entries["cache/sub/nested.7z"].Contents);
        Assert.Equal("list", entries["modpack_maker_list.txt"].Contents);
        Assert.Equal("mods", entries["modlist.txt"].Contents);
        // full-install skips extracting files whose size and modified time match
        Assert.Equal(
            File.GetLastWriteTimeUtc(Path.Join(Cache, "addon.zip")),
            entries["cache/addon.zip"].ModificationTime.UtcDateTime,
            TimeSpan.FromSeconds(1)
        );
    }

    [Fact]
    public async Task Backup_written_into_the_cache_doesnt_pack_itself()
    {
        WriteBackupSources();
        var output = Path.Join(Cache, "backup.tar");

        await OfflineBackupUtility.CreateAsync(
            Cache,
            ModPackMakerList,
            ModList,
            output,
            null,
            default
        );

        var entries = ReadTar(output);
        Assert.DoesNotContain("cache/backup.tar", entries.Keys);
        Assert.DoesNotContain("cache/backup.tar.partial", entries.Keys);
    }

    [Fact]
    public async Task Cancelled_backup_leaves_nothing_behind()
    {
        WriteBackupSources();
        var output = _dir.Join("backup.tar");
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OfflineBackupUtility.CreateAsync(
                Cache,
                ModPackMakerList,
                ModList,
                output,
                // cancelled once the first file's bytes are being read
                _ => cts.Cancel(),
                cts.Token
            )
        );

        Assert.False(File.Exists(output));
        Assert.False(File.Exists($"{output}.partial"));
    }

    private void WriteBackupSources()
    {
        _dir.WriteFile(Path.Join("cache", "addon.zip"), "addon");
        _dir.WriteFile(Path.Join("cache", "sub", "nested.7z"), "nested");
        // dotfiles are hidden on Linux and macOS, and tar includes them
        _dir.WriteFile(Path.Join("cache", ".hidden"), "hidden");
        Directory.CreateDirectory(Path.Join(Cache, "empty"));
        _dir.WriteFile(Path.Join("profile", "modpack_maker_list.txt"), "list");
        _dir.WriteFile(Path.Join("profile", "modlist.txt"), "mods");
    }

    private static Dictionary<string, (string? Contents, DateTimeOffset ModificationTime)> ReadTar(
        string path
    )
    {
        using var reader = new TarReader(File.OpenRead(path));
        var entries = new Dictionary<string, (string?, DateTimeOffset)>();
        while (reader.GetNextEntry() is { } entry)
        {
            string? contents = null;
            if (entry.DataStream is { } data)
            {
                using var text = new StreamReader(data);
                contents = text.ReadToEnd();
            }
            entries[entry.Name] = (contents, entry.ModificationTime);
        }
        return entries;
    }

    /// <summary>
    /// A bare clone like the installer makes, with main as a remote branch
    /// </summary>
    private void WriteStalkerGammaRepo(params (string Path, string Contents)[] files)
    {
        var path = OfflineBackupUtility.GetStalkerGammaRepoPath(Cache);
        Repository.Init(path, isBare: true);
        using var repo = new Repository(path);
        var tree = new TreeDefinition();
        foreach (var (file, contents) in files)
        {
            tree.Add(
                file,
                repo.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes(contents))),
                Mode.NonExecutableFile
            );
        }
        var signature = new Signature("test", "test@example.com", DateTimeOffset.UnixEpoch);
        var commit = repo.ObjectDatabase.CreateCommit(
            signature,
            signature,
            "fake",
            repo.ObjectDatabase.CreateTree(tree),
            [],
            false
        );
        repo.Refs.Add("refs/remotes/origin/main", commit.Id);
    }
}
