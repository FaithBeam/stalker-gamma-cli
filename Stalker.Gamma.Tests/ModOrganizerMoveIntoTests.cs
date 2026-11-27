using Stalker.Gamma.ModOrganizer.DownloadModOrganizer;

namespace Stalker.Gamma.Tests;

/// <summary>
/// Mod Organizer is extracted beside the install and then moved into it
/// </summary>
public class ModOrganizerMoveIntoTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Write(string path, string text)
    {
        var full = _dir.Join(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    [Fact]
    public void Replaces_files_merges_folders_and_keeps_everything_else()
    {
        Write("staging/ModOrganizer.exe", "new");
        Write("staging/plugins/new.dll", "new");
        Directory.CreateDirectory(_dir.Join("staging/empty"));
        Write("gamma/ModOrganizer.exe", "old");
        Write("gamma/plugins/kept.dll", "old");
        Write("gamma/mods/addon/file.txt", "addon");

        DownloadModOrganizerService.MoveInto(_dir.Join("staging"), _dir.Join("gamma"));

        Assert.Equal("new", File.ReadAllText(_dir.Join("gamma/ModOrganizer.exe")));
        Assert.Equal("new", File.ReadAllText(_dir.Join("gamma/plugins/new.dll")));
        Assert.Equal("old", File.ReadAllText(_dir.Join("gamma/plugins/kept.dll")));
        Assert.Equal("addon", File.ReadAllText(_dir.Join("gamma/mods/addon/file.txt")));
        Assert.True(Directory.Exists(_dir.Join("gamma/empty")));
        Assert.Empty(
            Directory.EnumerateFiles(_dir.Join("staging"), "*", SearchOption.AllDirectories)
        );
    }
}
