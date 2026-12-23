using Stalker.Gamma.AnomalyEngines;

namespace Stalker.Gamma.Tests;

/// <summary>
/// However many engines are installed, the one from before the first install can be restored
/// </summary>
public class OriginalEngineBackupTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Dictionary<string, string> _original;
    private int _installs;

    private string Anomaly => _dir.Join("anomaly");
    private string Backups => _dir.Join("engine-backups");

    public OriginalEngineBackupTests()
    {
        _dir.WriteFile("anomaly/bin/dx10.exe", "gamma dx10");
        _dir.WriteFile("anomaly/bin/dx11.exe", "gamma dx11");
        _dir.WriteFile("anomaly/gamedata/a.script", "gamma script");
        _original = Snapshot();
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Restores_the_original_after_several_installs()
    {
        await InstallAsync("a", ["gamedata/a.script"], ("bin/dx11.exe", "a"), ("bin/a.dll", "a"));
        // the original's dx10.exe is only in this install's backup
        await InstallAsync("b", [], ("bin/dx10.exe", "b"), ("bin/dx11.exe", "b"), ("b.db0", "b"));
        await InstallAsync("c", [], ("bin/dx10.exe", "c"), ("bin/a.dll", "c"), ("b.db0", "c"));

        // the newest one's and the original's
        Assert.Equal(2, Directory.GetDirectories(Backups).Length);

        Assert.NotNull(await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly));
        Assert.Equal(_original, Snapshot());

        // the newest can't be restored on its own now, but the original can be again
        Assert.Null(AnomalyEngineBackup.FindNewest(Backups));
        _dir.WriteFile("anomaly/bin/dx10.exe", "broken");
        Assert.NotNull(await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly));
        Assert.Equal(_original, Snapshot());
    }

    [Fact]
    public async Task Restores_the_original_after_one_install()
    {
        await InstallAsync("a", [], ("bin/dx11.exe", "a"), ("bin/a.dll", "a"));

        Assert.NotNull(await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly));

        Assert.Equal(_original, Snapshot());
        Assert.NotNull(AnomalyEngineBackup.FindNewest(Backups));
    }

    [Fact]
    public async Task Original_survives_restoring_the_newest_in_between()
    {
        await InstallAsync("a", [], ("bin/dx11.exe", "a"));
        await InstallAsync("b", [], ("bin/dx10.exe", "b"), ("bin/b.dll", "b"));
        await AnomalyEngineBackup.RestoreAsync(AnomalyEngineBackup.FindNewest(Backups)!, Anomaly);
        await InstallAsync("c", [], ("bin/dx11.exe", "c"), ("bin/c.dll", "c"));

        Assert.NotNull(await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly));
        Assert.Equal(_original, Snapshot());
    }

    [Fact]
    public async Task Engine_replaced_by_a_gamma_update_is_the_new_original()
    {
        await InstallAsync("a", [], ("bin/dx11.exe", "a"));
        await InstallAsync("b", [], ("bin/dx11.exe", "b"));
        _dir.WriteFile("anomaly/bin/dx11.exe", "gamma's update");
        await InstallAsync("c", [], ("bin/dx11.exe", "c"));

        Assert.Null(AnomalyEngineBackup.FindOriginal(Backups));
        await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly);
        Assert.Equal("gamma's update", File.ReadAllText(_dir.Join("anomaly/bin/dx11.exe")));
    }

    [Fact]
    public async Task Deleted_exe_doesnt_make_the_engine_the_original()
    {
        await InstallAsync("a", [], ("bin/dx10.exe", "a"), ("bin/dx11.exe", "a"));
        File.Delete(_dir.Join("anomaly/bin/dx10.exe"));
        await InstallAsync("b", [], ("bin/dx11.exe", "b"));

        await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly);
        Assert.Equal(_original, Snapshot());
    }

    [Fact]
    public async Task Original_that_an_older_version_deleted_isnt_restored()
    {
        await InstallAsync("a", [], ("bin/dx11.exe", "a"));
        Directory.Delete(Backups, true);
        await InstallAsync("b", [], ("bin/dx11.exe", "b"));
        Assert.Null(await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly));

        // nor is an engine's backup taken for the original's by a later install
        await InstallAsync("c", [], ("bin/dx11.exe", "c"));
        Assert.Null(AnomalyEngineBackup.FindOriginal(Backups));
        Assert.Null(await AnomalyEngineBackup.RestoreOriginalAsync(Backups, Anomaly));
        Assert.Equal("c", File.ReadAllText(_dir.Join("anomaly/bin/dx11.exe")));
    }

    /// <summary>
    /// What anomaly engine install does, without an archive
    /// </summary>
    private async Task InstallAsync(
        string tag,
        string[] moveAside,
        params (string Path, string Content)[] files
    )
    {
        var fromInstall = await AnomalyEngineBackup.IsFromInstallAsync(Backups, Anomaly);
        var backup = Path.Join(Backups, $"2026-12-23_08-00-{_installs++:00}_engine_{tag}");
        var backedUp = new List<string>();
        foreach (
            var file in moveAside
                .Concat(files.Select(x => x.Path))
                .Append(InstalledAnomalyEngine.FileName)
                .Where(x => File.Exists(Path.Join(Anomaly, x)))
        )
        {
            var to = Path.Join(backup, file);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(Path.Join(Anomaly, file), to);
            backedUp.Add(file);
        }
        foreach (var (path, content) in files)
        {
            _dir.WriteFile($"anomaly/{path}", content);
        }
        var installed = await InstalledAnomalyEngine.CreateAsync(
            new AnomalyEngineRelease(AnomalyEngine.ModdedExes, tag, "e.zip", "", 0, null),
            DateTimeOffset.UtcNow,
            files.Select(x => (Path.Join(Anomaly, x.Path), x.Path)),
            default
        );
        await installed.WriteAsync(Anomaly);
        await AnomalyEngineBackup.WriteManifestAsync(
            backup,
            new AnomalyEngineManifest(
                "modded-exes",
                tag,
                "e.zip",
                files.Select(x => x.Path).ToList(),
                backedUp
            )
        );

        if (fromInstall)
        {
            await AnomalyEngineBackup.KeepOriginalAsync(Backups, backup);
        }
        else
        {
            AnomalyEngineBackup.StartNewOriginal(Backups, backup);
        }
        foreach (
            var older in Directory
                .GetDirectories(Backups)
                .Where(x => x != backup && AnomalyEngineBackup.IsBackupName(Path.GetFileName(x)))
        )
        {
            Directory.Delete(older, true);
        }
    }

    private Dictionary<string, string> Snapshot() =>
        Directory
            .EnumerateFiles(Anomaly, "*", SearchOption.AllDirectories)
            .ToDictionary(x => Path.GetRelativePath(Anomaly, x), File.ReadAllText);
}
