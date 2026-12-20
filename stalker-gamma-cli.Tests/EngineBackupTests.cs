using stalker_gamma_cli.Commands;

namespace stalker_gamma_cli.Tests;

/// <summary>
/// Only the newest engine backup is kept
/// </summary>
public sealed class EngineBackupTests : IDisposable
{
    private readonly string _backups = Path.Join(
        Path.GetTempPath(),
        "stalker-gamma-cli-tests",
        Guid.NewGuid().ToString("N"),
        "engine-backups"
    );

    public void Dispose()
    {
        var root = Path.GetDirectoryName(_backups)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    private string Create(string name)
    {
        var dir = Path.Join(_backups, name);
        Directory.CreateDirectory(Path.Join(dir, "bin"));
        File.WriteAllText(Path.Join(dir, "bin", "AnomalyDX11AVX.exe"), "exe");
        return dir;
    }

    [Fact]
    public void Deletes_the_older_backups()
    {
        var older = Create("2026-12-19_08-00-00_next-ray_v0.3.0");
        var oldest = Create("2026-12-01_08-00-00_someone_fork_1.0");
        var newest = Create("2026-12-20_10-02-46_modded-exes_2026.12.19");

        var deleted = AnomalyEngineCmd.DeleteOlderBackups(newest);

        Assert.Equal([oldest, older], deleted.Order());
        Assert.Equal([newest], Directory.GetDirectories(_backups));
    }

    [Fact]
    public void Leaves_what_isnt_a_backup_alone()
    {
        var mine = Create("my gamedata");
        var newest = Create("2026-12-20_10-02-46_modded-exes_2026.12.19");

        Assert.Empty(AnomalyEngineCmd.DeleteOlderBackups(newest));
        Assert.True(Directory.Exists(mine));
    }
}

public sealed class SummarizeFilesTests
{
    [Fact]
    public void Lists_a_few_files() =>
        Assert.Equal("a, b", AnomalyEngineCmd.Summarize(["a", "b"], max: 2));

    [Fact]
    public void Counts_the_rest() =>
        Assert.Equal(
            "a, b and 3 more",
            AnomalyEngineCmd.Summarize(["a", "b", "c", "d", "e"], max: 2)
        );
}
