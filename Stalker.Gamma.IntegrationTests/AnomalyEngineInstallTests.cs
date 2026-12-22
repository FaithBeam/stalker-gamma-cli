using System.IO.Compression;
using Stalker.Gamma.AnomalyEngines;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Services;
using Stalker.Gamma.Tests;

namespace Stalker.Gamma.IntegrationTests;

/// <summary>
/// An engine is extracted into the Anomaly folder, and what it replaces is moved into a backup
/// </summary>
public class AnomalyEngineInstallTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly AnomalyEngineInstaller _installer = new(
        null!, // nothing is downloaded
        new ArchiveService(),
        new GammaProgress()
    );

    private string Anomaly => _dir.Join("anomaly");
    private string Backup => _dir.Join("backup");

    public AnomalyEngineInstallTests()
    {
        NativeSevenZip.EnsureLoaded();
        _dir.WriteFile("anomaly/bin/AnomalyDX11AVX.exe", "gamma's exe");
        _dir.WriteFile("anomaly/bin/AnomalyDX11.exe", "gamma's other exe");
        _dir.WriteFile("anomaly/gamedata/scripts/ui_options_modded_exes.script", "gamma's script");
        _dir.WriteFile("anomaly/db/mods/000_shader_placeholder.db0", "placeholder");
    }

    public void Dispose() => _dir.Dispose();

    [SevenZipFact]
    public async Task Modded_exes_replace_the_exes_and_back_them_up()
    {
        var archive = CreateArchive(
            ("bin/AnomalyDX11AVX.exe", "new exe"),
            ("bin/sl.common.dll", "streamline"),
            ("db/mods/00_modded_exes_gamedata.db0", "engine gamedata")
        );

        var result = await InstallAsync(AnomalyEngine.ModdedExes, archive);

        Assert.Equal(
            ["bin/AnomalyDX11AVX.exe", "bin/sl.common.dll", "db/mods/00_modded_exes_gamedata.db0"],
            result.Files
        );
        Assert.Equal(["bin/AnomalyDX11AVX.exe"], result.BackedUp);
        Assert.Equal(Backup, result.BackupDir);
        Assert.Equal("new exe", Read(Anomaly, "bin/AnomalyDX11AVX.exe"));
        Assert.Equal("streamline", Read(Anomaly, "bin/sl.common.dll"));
        Assert.Equal("gamma's exe", Read(Backup, "bin/AnomalyDX11AVX.exe"));
        // what it doesn't replace is left alone
        Assert.Equal("gamma's other exe", Read(Anomaly, "bin/AnomalyDX11.exe"));
        Assert.Equal(
            "gamma's script",
            Read(Anomaly, "gamedata/scripts/ui_options_modded_exes.script")
        );
        Assert.False(Directory.Exists(Path.Join(Anomaly, ".engine.extracting")));
    }

    [SevenZipFact]
    public async Task Next_ray_moves_gamedata_into_the_backup()
    {
        var archive = CreateArchive(("bin/AnomalyDX11AVX.exe", "neXt-Ray"));

        var result = await InstallAsync(AnomalyEngine.NextRay, archive);

        Assert.Equal(["gamedata", "bin/AnomalyDX11AVX.exe"], result.BackedUp);
        Assert.False(Directory.Exists(Path.Join(Anomaly, "gamedata")));
        Assert.Equal(
            "gamma's script",
            Read(Backup, "gamedata/scripts/ui_options_modded_exes.script")
        );
        Assert.Equal("neXt-Ray", Read(Anomaly, "bin/AnomalyDX11AVX.exe"));
    }

    [SevenZipFact]
    public async Task Engine_that_replaces_nothing_leaves_no_backup()
    {
        var archive = CreateArchive(("bin/new.dll", "new"));

        var result = await InstallAsync(AnomalyEngine.ModdedExes, archive);

        Assert.Empty(result.BackedUp);
        Assert.Null(result.BackupDir);
        Assert.False(Directory.Exists(Backup));
    }

    [SevenZipFact]
    public async Task Archive_with_its_files_in_a_folder_is_extracted_from_that_folder()
    {
        var archive = CreateArchive(("Engine 1.0/bin/AnomalyDX11AVX.exe", "new exe"));

        var result = await InstallAsync(AnomalyEngine.ModdedExes, archive);

        Assert.Equal(["bin/AnomalyDX11AVX.exe"], result.Files);
        Assert.Equal("new exe", Read(Anomaly, "bin/AnomalyDX11AVX.exe"));
    }

    [SevenZipTheory]
    [InlineData("")]
    [InlineData("quark-engine/")]
    public async Task Exes_at_the_root_go_in_bin_and_folders_in_the_anomaly_folder(string folder)
    {
        // as quark-engine's AnomalyDX11AVX.rar is laid out
        var archive = CreateArchive(
            ($"{folder}AnomalyDX11AVX.exe", "quark"),
            ($"{folder}nvngx_dlss.dll", "dlss"),
            ($"{folder}gamedata/scripts/ui_options_modded_exes.script", "quark's script")
        );

        var result = await InstallAsync(
            AnomalyEngine.Parse("quark-engine-stalker/quark-engine")!,
            archive
        );

        Assert.Equal(
            [
                "bin/AnomalyDX11AVX.exe",
                "bin/nvngx_dlss.dll",
                "gamedata/scripts/ui_options_modded_exes.script",
            ],
            result.Files
        );
        Assert.Equal("quark", Read(Anomaly, "bin/AnomalyDX11AVX.exe"));
        Assert.Equal("dlss", Read(Anomaly, "bin/nvngx_dlss.dll"));
        Assert.Equal(
            "quark's script",
            Read(Anomaly, "gamedata/scripts/ui_options_modded_exes.script")
        );
        Assert.Equal(
            "gamma's script",
            Read(Backup, "gamedata/scripts/ui_options_modded_exes.script")
        );
        Assert.False(File.Exists(Path.Join(Anomaly, "AnomalyDX11AVX.exe")));
    }

    [SevenZipFact]
    public async Task Restoring_puts_the_anomaly_folder_back_as_it_was()
    {
        var before = Snapshot();
        var archive = CreateArchive(
            ("bin/AnomalyDX11AVX.exe", "neXt-Ray"),
            ("bin/AnomalyDX11AVX.sym", "symbols"),
            ("db/mods/00_modded_exes_gamedata.db0", "engine gamedata")
        );
        var result = await InstallAsync(AnomalyEngine.NextRay, archive);
        await AnomalyEngineBackup.WriteManifestAsync(
            Backup,
            new AnomalyEngineManifest(
                "next-ray",
                "1.0",
                "engine.zip",
                [.. result.Files],
                [.. result.BackedUp]
            )
        );
        Assert.NotEqual(before, Snapshot());

        await AnomalyEngineBackup.RestoreAsync(Backup, Anomaly);

        Assert.Equal(before, Snapshot());
    }

    /// <summary>
    /// Every file in the Anomaly folder and its contents
    /// </summary>
    private Dictionary<string, string> Snapshot() =>
        Directory
            .EnumerateFiles(Anomaly, "*", SearchOption.AllDirectories)
            .ToDictionary(x => Path.GetRelativePath(Anomaly, x), File.ReadAllText);

    [SevenZipFact]
    public async Task Archive_without_a_bin_folder_isnt_installed()
    {
        // e.g. a release's debug symbols
        var archive = CreateArchive(("AnomalyDX11AVX.pdb", "symbols"));

        var e = await Assert.ThrowsAsync<AnomalyEngineException>(() =>
            InstallAsync(AnomalyEngine.NextRay, archive)
        );

        Assert.Contains("no bin folder", e.Message);
        Assert.Equal(
            "gamma's script",
            Read(Anomaly, "gamedata/scripts/ui_options_modded_exes.script")
        );
        Assert.False(File.Exists(Path.Join(Anomaly, "AnomalyDX11AVX.pdb")));
        Assert.False(Directory.Exists(Backup));
    }

    [SevenZipFact]
    public async Task Failure_puts_back_what_was_moved()
    {
        var archive = CreateArchive(
            ("bin/AnomalyDX11AVX.exe", "neXt-Ray"),
            ("bin/sl.common.dll", "streamline")
        );
        // a folder where a file goes can't be replaced, like a file the game has open
        Directory.CreateDirectory(Path.Join(Anomaly, "bin", "sl.common.dll"));

        // IOException, or UnauthorizedAccessException on Windows
        await Assert.ThrowsAnyAsync<Exception>(() => InstallAsync(AnomalyEngine.NextRay, archive));

        Assert.Equal("gamma's exe", Read(Anomaly, "bin/AnomalyDX11AVX.exe"));
        Assert.Equal(
            "gamma's script",
            Read(Anomaly, "gamedata/scripts/ui_options_modded_exes.script")
        );
        Assert.False(Directory.Exists(Backup));
        Assert.False(Directory.Exists(Path.Join(Anomaly, ".engine.extracting")));
        Assert.False(File.Exists(Path.Join(Anomaly, InstalledAnomalyEngine.FileName)));
    }

    [SevenZipFact]
    public async Task Records_the_installed_engine_until_its_exes_change()
    {
        await InstallAsync(
            AnomalyEngine.NextRay,
            CreateArchive(("bin/AnomalyDX11AVX.exe", "neXt-Ray"))
        );

        var installed = await InstalledAnomalyEngine.ReadAsync(Anomaly);
        Assert.Equal("next-ray", installed?.Engine);
        Assert.Equal("1.0", installed?.Tag);
        Assert.Equal("engine.zip", installed?.Asset);
        Assert.Equal(["bin/AnomalyDX11AVX.exe"], installed?.ExeSha256.Keys);

        // as a GAMMA update does
        _dir.WriteFile("anomaly/bin/AnomalyDX11AVX.exe", "gamma's new exe");
        Assert.Null(await InstalledAnomalyEngine.ReadAsync(Anomaly));
    }

    [SevenZipFact]
    public async Task Restoring_puts_back_the_record_of_the_engine_before()
    {
        await InstallAsync(
            AnomalyEngine.NextRay,
            CreateArchive(("bin/AnomalyDX11AVX.exe", "neXt-Ray"))
        );
        Directory.Delete(Backup, true);
        File.Delete(_dir.Join("engine.zip"));
        var result = await InstallAsync(
            AnomalyEngine.ModdedExes,
            CreateArchive(("bin/AnomalyDX11AVX.exe", "modded exes"))
        );
        Assert.Equal(["bin/AnomalyDX11AVX.exe"], result.BackedUp);
        Assert.Equal(
            "modded-exes",
            (await InstalledAnomalyEngine.ReadAsync(Anomaly))?.Engine
        );

        var restored = await AnomalyEngineBackup.RestoreAsync(Backup, Anomaly);

        Assert.Equal(["bin/AnomalyDX11AVX.exe"], restored.Restored);
        Assert.Equal("next-ray", (await InstalledAnomalyEngine.ReadAsync(Anomaly))?.Engine);
    }

    private Task<AnomalyEngineInstallResult> InstallAsync(AnomalyEngine engine, string archive) =>
        _installer.InstallAsync(
            new AnomalyEngineRelease(engine, "1.0", Path.GetFileName(archive), "", 0, null),
            archive,
            Anomaly,
            Backup
        );

    private string CreateArchive(params (string Path, string Content)[] files)
    {
        var path = _dir.Join("engine.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
        return path;
    }

    private static string Read(string dir, string relativePath) =>
        File.ReadAllText(Path.Join(dir, relativePath));
}
