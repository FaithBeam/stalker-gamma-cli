using Stalker.Gamma.AnomalyEngines;

namespace Stalker.Gamma.Tests;

/// <summary>
/// Restoring a backup puts the Anomaly folder back as it was before the install
/// </summary>
public class AnomalyEngineBackupTests : IDisposable
{
    private readonly TempDir _dir = new();

    private string Anomaly => _dir.Join("anomaly");
    private string Backups => _dir.Join("engine-backups");
    private string Backup => _dir.Join("engine-backups", "2026-12-20_11-03-15_quark_v1.5.5");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Finds_the_newest_backup()
    {
        Directory.CreateDirectory(Path.Join(Backups, "2026-12-19_08-00-00_next-ray_v0.3.0"));
        Directory.CreateDirectory(Path.Join(Backups, "2026-12-20_10-02-46_modded-exes_2026.12.19"));
        Directory.CreateDirectory(Path.Join(Backups, "zzz not a backup"));

        Assert.Equal(
            Path.Join(Backups, "2026-12-20_10-02-46_modded-exes_2026.12.19"),
            AnomalyEngineBackup.FindNewest(Backups)
        );
    }

    [Fact]
    public void No_backups_is_null()
    {
        Assert.Null(AnomalyEngineBackup.FindNewest(Backups));
        Directory.CreateDirectory(Path.Join(Backups, "my notes"));
        Assert.Null(AnomalyEngineBackup.FindNewest(Backups));
    }

    [Fact]
    public async Task Deletes_what_the_engine_added_and_puts_back_what_it_replaced()
    {
        // quark replaced the exe and one of GAMMA's scripts, and added a script and a dll
        _dir.WriteFile("anomaly/bin/AnomalyDX11AVX.exe", "quark");
        _dir.WriteFile("anomaly/bin/nvngx_dlss.dll", "quark's dlss");
        _dir.WriteFile("anomaly/gamedata/scripts/_g.script", "quark's _g");
        _dir.WriteFile("anomaly/gamedata/scripts/quark/panel.script", "quark's panel");
        _dir.WriteFile("anomaly/gamedata/scripts/gamma_only.script", "gamma");
        _dir.WriteFile(
            "engine-backups/2026-12-20_11-03-15_quark_v1.5.5/bin/AnomalyDX11AVX.exe",
            "neXt-Ray"
        );
        _dir.WriteFile(
            "engine-backups/2026-12-20_11-03-15_quark_v1.5.5/gamedata/scripts/_g.script",
            "gamma's _g"
        );
        await AnomalyEngineBackup.WriteManifestAsync(
            Backup,
            new AnomalyEngineManifest(
                "quark-engine-stalker/quark-engine",
                "v1.5.5",
                "AnomalyDX11AVX.rar",
                [
                    "bin/AnomalyDX11AVX.exe",
                    "bin/nvngx_dlss.dll",
                    "gamedata/scripts/_g.script",
                    "gamedata/scripts/quark/panel.script",
                ],
                ["bin/AnomalyDX11AVX.exe", "gamedata/scripts/_g.script"]
            )
        );

        var result = await AnomalyEngineBackup.RestoreAsync(Backup, Anomaly);

        Assert.Equal(["bin/nvngx_dlss.dll", "gamedata/scripts/quark/panel.script"], result.Removed);
        Assert.Equal(["bin/AnomalyDX11AVX.exe", "gamedata/scripts/_g.script"], result.Restored);
        Assert.Equal("v1.5.5", result.Manifest?.Tag);
        Assert.Equal("neXt-Ray", File.ReadAllText(_dir.Join("anomaly/bin/AnomalyDX11AVX.exe")));
        Assert.Equal(
            "gamma's _g",
            File.ReadAllText(_dir.Join("anomaly/gamedata/scripts/_g.script"))
        );
        Assert.False(File.Exists(_dir.Join("anomaly/bin/nvngx_dlss.dll")));
        // the folder it left empty is gone, the ones with GAMMA's files aren't
        Assert.False(Directory.Exists(_dir.Join("anomaly/gamedata/scripts/quark")));
        Assert.Equal(
            "gamma",
            File.ReadAllText(_dir.Join("anomaly/gamedata/scripts/gamma_only.script"))
        );
        // nor is the record copied into the Anomaly folder, and the backup is kept
        Assert.False(File.Exists(Path.Join(Anomaly, AnomalyEngineBackup.ManifestFileName)));
        Assert.Equal("neXt-Ray", File.ReadAllText(Path.Join(Backup, "bin", "AnomalyDX11AVX.exe")));
    }

    [Fact]
    public async Task Backup_without_a_record_only_puts_files_back()
    {
        _dir.WriteFile("anomaly/bin/AnomalyDX11AVX.exe", "modded exes 2026.11.27");
        _dir.WriteFile("anomaly/bin/AnomalyDX11AVX.sym", "neXt-Ray's symbols");
        _dir.WriteFile(
            "engine-backups/2026-12-20_11-03-15_quark_v1.5.5/bin/AnomalyDX11AVX.exe",
            "neXt-Ray"
        );

        var result = await AnomalyEngineBackup.RestoreAsync(Backup, Anomaly);

        Assert.Null(result.Manifest);
        Assert.Empty(result.Removed);
        Assert.Equal(["bin/AnomalyDX11AVX.exe"], result.Restored);
        Assert.Equal("neXt-Ray", File.ReadAllText(_dir.Join("anomaly/bin/AnomalyDX11AVX.exe")));
        Assert.True(File.Exists(_dir.Join("anomaly/bin/AnomalyDX11AVX.sym")));
    }

    [Fact]
    public async Task Files_from_browsing_the_backup_arent_restored()
    {
        _dir.WriteFile("anomaly/.DS_Store", "anomaly's");
        foreach (var file in new[] { ".DS_Store", "bin/Thumbs.db", "bin/desktop.ini", "bin/a.exe" })
        {
            _dir.WriteFile($"engine-backups/2026-12-20_11-03-15_quark_v1.5.5/{file}", "backup's");
        }

        var result = await AnomalyEngineBackup.RestoreAsync(Backup, Anomaly);

        Assert.Equal(["bin/a.exe"], result.Restored);
        Assert.Equal("anomaly's", File.ReadAllText(_dir.Join("anomaly/.DS_Store")));
        Assert.Equal(
            ["a.exe"],
            Directory.GetFiles(_dir.Join("anomaly/bin")).Select(Path.GetFileName)
        );
    }

    [Fact]
    public void Unreadable_record_is_treated_as_none()
    {
        _dir.WriteFile(
            $"engine-backups/2026-12-20_11-03-15_quark_v1.5.5/{AnomalyEngineBackup.ManifestFileName}",
            "{ not json"
        );

        Assert.Null(AnomalyEngineBackup.ReadManifest(Backup));
    }
}
