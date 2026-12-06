using System.Security.Cryptography;
using System.Text;
using LibGit2Sharp;
using stalker_gamma_cli.Utilities;
using Stalker.Gamma.GammaInstallerServices.SpecialRepos;

namespace stalker_gamma_cli.Tests;

public sealed class AnomalyChecksumUtilityTests : IDisposable
{
    private readonly string _anomaly = Path.Join(
        Path.GetTempPath(),
        "stalker-gamma-cli-tests",
        Guid.NewGuid().ToString("N")
    );
    private readonly AnomalyCmdTestHelper _helper;

    public AnomalyChecksumUtilityTests() => _helper = new AnomalyCmdTestHelper(_anomaly);

    private string Gamma => $"{_anomaly}-gamma";

    public void Dispose()
    {
        if (Directory.Exists(Gamma))
        {
            foreach (
                var file in new DirectoryInfo(Gamma).EnumerateFiles(
                    "*",
                    SearchOption.AllDirectories
                )
            )
            {
                // git writes its objects read-only, which Windows won't delete
                file.IsReadOnly = false;
            }
            Directory.Delete(Gamma, true);
        }
        if (Directory.Exists(_anomaly))
        {
            foreach (
                var file in new DirectoryInfo(_anomaly).EnumerateFiles(
                    "*",
                    SearchOption.AllDirectories
                )
            )
            {
                file.IsReadOnly = false;
            }
            Directory.Delete(_anomaly, true);
        }
    }

    private static string Md5(string contents) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(contents)));

    private string Write(string relativePath, string contents)
    {
        var path = Path.Join(_anomaly, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    private void WriteChecksums(string contents) =>
        Write(Path.Join("tools", "checksums.md5"), contents);

    private string Sep(string path) => path.Replace('/', Path.DirectorySeparatorChar);

    [Fact]
    public void Parses_binary_and_text_mode_lines_with_either_separator()
    {
        var md5 = new string('a', 32);

        var result = AnomalyChecksumUtility.Parse(
            _anomaly,
            [
                $"{md5} *bin\\AnomalyDX11.exe",
                $"{md5.ToUpperInvariant()}  db/mods/a.db",
                "",
                $"{md5} *fsgame.ltx  ",
            ]
        );

        Assert.Empty(result.InvalidLines);
        Assert.Equal(
            [Sep("bin/AnomalyDX11.exe"), Sep("db/mods/a.db"), "fsgame.ltx"],
            result.Checksums.Select(x => x.RelativePath)
        );
        Assert.All(result.Checksums, x => Assert.Equal(md5, x.Md5));
        Assert.Equal(
            Path.GetFullPath(Path.Join(_anomaly, "bin", "AnomalyDX11.exe")),
            result.Checksums[0].FullPath
        );
    }

    [Fact]
    public void Reports_lines_that_arent_checksums()
    {
        var md5 = new string('a', 32);

        var result = AnomalyChecksumUtility.Parse(
            _anomaly,
            ["not a checksum", $"{md5} *fsgame.ltx", "abc *short.txt", md5, $"{md5} *"]
        );

        Assert.Equal([1, 3, 4, 5], result.InvalidLines);
        Assert.Single(result.Checksums);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public async Task Reads_crlf_and_lf_files(string newLine)
    {
        WriteChecksums(string.Join(newLine, $"{Md5("a")} *a.txt", $"{Md5("b")} *bin\\b.txt", ""));

        var result = await AnomalyChecksumUtility.ParseAsync(
            _anomaly,
            AnomalyChecksumUtility.GetChecksumsPath(_anomaly)
        );

        Assert.Empty(result.InvalidLines);
        Assert.Equal(["a.txt", Sep("bin/b.txt")], result.Checksums.Select(x => x.RelativePath));
    }

    [Fact]
    public async Task Checks_each_file_in_order()
    {
        Write("ok.txt", "ok");
        Write("corrupt.txt", "changed");
        var checksums = AnomalyChecksumUtility
            .Parse(
                _anomaly,
                [
                    $"{Md5("ok")} *ok.txt",
                    $"{Md5("corrupt")} *corrupt.txt",
                    $"{Md5("missing")} *missing.txt",
                    // a hash in uppercase still matches
                    $"{Md5("ok").ToUpperInvariant()} *ok.txt",
                ]
            )
            .Checksums;

        var results = await Task.WhenAll(AnomalyChecksumUtility.Check(checksums));

        Assert.Equal(
            [ChecksumStatus.Ok, ChecksumStatus.Corrupt, ChecksumStatus.NotFound, ChecksumStatus.Ok],
            results.Select(x => x.Status)
        );
    }

    [Fact]
    public async Task Reports_a_file_that_cant_be_read()
    {
        var path = Write("locked.txt", "locked");
        var checksums = AnomalyChecksumUtility
            .Parse(_anomaly, [$"{Md5("locked")} *locked.txt"])
            .Checksums;

        AnomalyChecksumUtility.Result result;
        using (Lock(path))
        {
            result = await AnomalyChecksumUtility.Check(checksums)[0];
        }

        Assert.Equal(ChecksumStatus.Unreadable, result.Status);
        Assert.NotNull(result.Error);
    }

    /// <summary>
    /// Makes a file unreadable until disposed, like the running game holding it open
    /// </summary>
    private static IDisposable Lock(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        File.SetUnixFileMode(path, UnixFileMode.None);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    [Fact]
    public async Task Command_passes_when_every_file_is_ok()
    {
        Write(Path.Join("bin", "AnomalyDX11.exe"), "exe");
        // only listed files are checked
        Write(Path.Join("appdata", "user.ltx"), "settings");
        WriteChecksums($"{Md5("exe")} *bin\\AnomalyDX11.exe\r\n");

        Assert.Equal(0, await _helper.Create().CheckAnomaly(CancellationToken.None));

        Assert.Empty(_helper.Errors);
        Assert.Contains("All 1 files OK", _helper.Messages);
    }

    [Fact]
    public async Task Command_fails_with_a_breakdown()
    {
        Write("corrupt.txt", "changed");
        var unreadable = Write("unreadable.txt", "unreadable");
        WriteChecksums(
            string.Join(
                "\r\n",
                $"{Md5("corrupt")} *corrupt.txt",
                $"{Md5("missing")} *missing.txt",
                $"{Md5("unreadable")} *unreadable.txt",
                "garbage"
            )
        );

        int exitCode;
        using (Lock(unreadable))
        {
            exitCode = await _helper.Create().CheckAnomaly(CancellationToken.None);
        }

        Assert.Equal(1, exitCode);
        Assert.Contains(
            "3 of 3 file(s) failed: 1 corrupt, 1 missing, 1 unreadable. Close the game and try again",
            _helper.Errors
        );
        Assert.Contains(_helper.Messages, x => x.Contains("Skipped line 4"));
    }

    [Fact]
    public async Task Command_fails_without_anomaly()
    {
        Assert.Equal(1, await _helper.Create().CheckAnomaly(CancellationToken.None));
        Assert.Contains(_helper.Errors, x => x.StartsWith("Anomaly directory"));
    }

    [Fact]
    public async Task Command_fails_without_checksums()
    {
        Directory.CreateDirectory(_anomaly);

        Assert.Equal(1, await _helper.Create().CheckAnomaly(CancellationToken.None));
        Assert.Contains(_helper.Errors, x => x.StartsWith("Checksum file"));
    }

    [Fact]
    public async Task Command_fails_with_no_checksums()
    {
        WriteChecksums("\r\n");

        Assert.Equal(1, await _helper.Create().CheckAnomaly(CancellationToken.None));
        Assert.Contains(_helper.Errors, x => x.EndsWith("has no checksums"));
    }

    /// <summary>
    /// Makes the Stalker_GAMMA repo a full install leaves in the downloads folder, with files
    /// that are moved into the Anomaly folder
    /// </summary>
    private void WriteGammaRepo(params (string AnomalyPath, string Contents)[] patches)
    {
        var repoPath = StalkerGammaRepo.GetRepoPath(Gamma);
        Repository.Init(repoPath, isBare: true);
        using var repo = new Repository(repoPath);
        var tree = new TreeDefinition();
        foreach (var (path, contents) in patches)
        {
            tree.Add(
                $"{StalkerGammaRepo.AnomalyPatchesFolder}/{path}",
                repo.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes(contents))),
                Mode.NonExecutableFile
            );
        }
        var signature = new Signature("test", "test@example.com", DateTimeOffset.UnixEpoch);
        var commit = repo.ObjectDatabase.CreateCommit(
            signature,
            signature,
            "patches",
            repo.ObjectDatabase.CreateTree(tree),
            [],
            false
        );
        repo.Refs.Add("refs/remotes/origin/main", commit.Id);
    }

    [Fact]
    public async Task A_file_gamma_replaces_is_changed_by_gamma()
    {
        Write("gamma.exe", "gamma");
        Write("other.exe", "other");
        Write("original.exe", "original");
        var checksums = AnomalyChecksumUtility
            .Parse(
                _anomaly,
                [
                    $"{Md5("anomaly")} *gamma.exe",
                    $"{Md5("anomaly")} *other.exe",
                    $"{Md5("original")} *original.exe",
                ]
            )
            .Checksums;
        WriteGammaRepo(("gamma.exe", "gamma"), ("other.exe", "gamma"), ("original.exe", "gamma"));
        var patches = StalkerGammaRepo.GetInstalledAnomalyPatches(Gamma, "main");

        var results = await Task.WhenAll(AnomalyChecksumUtility.Check(checksums, patches));

        Assert.Equal(
            [
                ChecksumStatus.ChangedByGamma,
                // matches neither Anomaly's nor GAMMA's
                ChecksumStatus.Corrupt,
                ChecksumStatus.Ok,
            ],
            results.Select(x => x.Status)
        );
    }

    [Fact]
    public async Task Command_passes_when_gamma_replaced_a_file()
    {
        Write(Path.Join("bin", "AnomalyDX11.exe"), "gamma exe");
        Write("fsgame.ltx", "fsgame");
        WriteChecksums(
            $"{Md5("anomaly exe")} *bin\\AnomalyDX11.exe\r\n{Md5("fsgame")} *fsgame.ltx"
        );
        WriteGammaRepo(("bin/AnomalyDX11.exe", "gamma exe"));
        var helper = new AnomalyCmdTestHelper(_anomaly, Gamma);

        Assert.Equal(0, await helper.Create().CheckAnomaly(CancellationToken.None));

        Assert.Empty(helper.Errors);
        Assert.Contains(helper.Messages, x => x.EndsWith("| CHANGED BY GAMMA"));
        Assert.Contains("All 2 files OK (1 changed by GAMMA)", helper.Messages);
    }

    [Fact]
    public async Task Command_says_why_without_the_gamma_repo()
    {
        Write(Path.Join("bin", "AnomalyDX11.exe"), "gamma exe");
        WriteChecksums($"{Md5("anomaly exe")} *bin\\AnomalyDX11.exe");

        Assert.Equal(1, await _helper.Create().CheckAnomaly(CancellationToken.None));

        Assert.Contains(_helper.Messages, x => x.Contains("can't be told apart from corrupt"));
        Assert.Contains("1 of 1 file(s) failed: 1 corrupt", _helper.Errors);
    }

    [Fact]
    public async Task Fsgame_ltx_is_changed_by_the_game_but_not_when_its_missing()
    {
        Write("fsgame.ltx", "edited by the game");
        Write(Path.Join("bin", "fsgame.ltx"), "not the game's");
        var checksums = AnomalyChecksumUtility
            .Parse(
                _anomaly,
                [
                    $"{Md5("fsgame")} *fsgame.ltx",
                    // only the one in the Anomaly folder is edited
                    $"{Md5("fsgame")} *bin\\fsgame.ltx",
                ]
            )
            .Checksums;

        var results = await Task.WhenAll(AnomalyChecksumUtility.Check(checksums));
        File.Delete(Path.Join(_anomaly, "fsgame.ltx"));
        // Check starts hashing every file at once, so wait for all of them: one still reading
        // bin\fsgame.ltx would stop Dispose deleting it on Windows
        var missing = (await Task.WhenAll(AnomalyChecksumUtility.Check(checksums)))[0];

        Assert.Equal(
            [ChecksumStatus.ChangedByGame, ChecksumStatus.Corrupt],
            results.Select(x => x.Status)
        );
        Assert.Equal(ChecksumStatus.NotFound, missing.Status);
    }

    [Fact]
    public async Task Command_passes_when_the_game_edited_fsgame_ltx()
    {
        Write("fsgame.ltx", "edited by the game");
        WriteChecksums($"{Md5("fsgame")} *fsgame.ltx");

        Assert.Equal(0, await _helper.Create().CheckAnomaly(CancellationToken.None));

        Assert.Contains("fsgame.ltx      | CHANGED BY GAME", _helper.Messages);
        Assert.Contains("All 1 files OK (1 changed by the game)", _helper.Messages);
    }
}
