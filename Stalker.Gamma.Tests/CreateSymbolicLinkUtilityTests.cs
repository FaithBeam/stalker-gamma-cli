using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.Tests;

public class CreateSymbolicLinkUtilityTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PowerShellCmdBuilder _powerShell = new();

    private string Downloads => _dir.Join("gamma", "downloads");
    private string Cache => _dir.Join("cache");

    public CreateSymbolicLinkUtilityTests()
    {
        Directory.CreateDirectory(_dir.Join("gamma"));
        Directory.CreateDirectory(Cache);
    }

    public void Dispose() => _dir.Dispose();

    private void Create() => CreateSymbolicLinkUtility.Create(Downloads, Cache, _powerShell);

    /// <summary>
    /// The link is made on unix, and queued for the elevated PowerShell on Windows
    /// </summary>
    private void AssertLinkedToCache()
    {
        if (OperatingSystem.IsWindows())
        {
            var cmd = Assert.Single(_powerShell.Build().Cmds);
            Assert.Contains("SymbolicLink", cmd);
            Assert.Contains(Downloads, cmd);
            Assert.Contains(Cache, cmd);
            Assert.False(Path.Exists(Downloads));
        }
        else
        {
            Assert.Equal(Cache, new DirectoryInfo(Downloads).LinkTarget);
        }
    }

    /// <returns>False on Windows without the right to create links, where the test can't run</returns>
    private bool TryLinkDownloadsTo(string target)
    {
        try
        {
            Directory.CreateSymbolicLink(Downloads, target);
            return true;
        }
        catch (Exception e)
            when (OperatingSystem.IsWindows() && e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    [Fact]
    public void Links_a_missing_folder()
    {
        Create();

        AssertLinkedToCache();
    }

    [Fact]
    public void Keeps_a_link_to_the_target()
    {
        if (!TryLinkDownloadsTo(Cache))
        {
            return;
        }

        Create();

        Assert.Empty(_powerShell.Build().Cmds);
        Assert.Equal(Cache, new DirectoryInfo(Downloads).LinkTarget);
    }

    [Fact]
    public void Keeps_a_relative_link_to_the_target()
    {
        if (!TryLinkDownloadsTo(Path.Join("..", "cache")))
        {
            return;
        }

        Create();

        Assert.Empty(_powerShell.Build().Cmds);
        Assert.Equal(Path.Join("..", "cache"), new DirectoryInfo(Downloads).LinkTarget);
    }

    [Fact]
    public void Replaces_a_link_to_another_folder_without_touching_it()
    {
        var oldCache = _dir.Join("old-cache");
        var oldArchive = _dir.WriteFile(Path.Join("old-cache", "addon.7z"));
        if (!TryLinkDownloadsTo(oldCache))
        {
            return;
        }

        Create();

        AssertLinkedToCache();
        Assert.True(File.Exists(oldArchive));
    }

    [Fact]
    public void Replaces_a_link_to_a_folder_that_is_gone()
    {
        if (!TryLinkDownloadsTo(_dir.Join("deleted-cache")))
        {
            return;
        }

        Create();

        AssertLinkedToCache();
    }

    [Fact]
    public void Moves_a_folders_contents_into_the_target_and_links_it()
    {
        _dir.WriteFile(Path.Join("gamma", "downloads", "addon.7z"), "addon");
        _dir.WriteFile(Path.Join("gamma", "downloads", "Stalker_GAMMA.git", "HEAD"), "ref");
        var readOnly = _dir.WriteFile(
            Path.Join("gamma", "downloads", "Stalker_GAMMA.git", "objects", "ab", "cdef"),
            "object"
        );
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        _dir.WriteFile(Path.Join("cache", "already-cached.zip"), "cached");

        Create();

        AssertLinkedToCache();
        Assert.Equal("addon", File.ReadAllText(Path.Join(Cache, "addon.7z")));
        Assert.Equal("ref", File.ReadAllText(Path.Join(Cache, "Stalker_GAMMA.git", "HEAD")));
        Assert.Equal(
            "object",
            File.ReadAllText(Path.Join(Cache, "Stalker_GAMMA.git", "objects", "ab", "cdef"))
        );
        Assert.Equal("cached", File.ReadAllText(Path.Join(Cache, "already-cached.zip")));
    }

    [Fact]
    public void Moves_what_it_can_and_names_what_is_in_both()
    {
        _dir.WriteFile(Path.Join("gamma", "downloads", "addon.7z"), "downloads copy");
        _dir.WriteFile(Path.Join("gamma", "downloads", "other.zip"), "other");
        _dir.WriteFile(Path.Join("cache", "addon.7z"), "cache copy");

        var e = Assert.Throws<SymbolicLinkConflictException>(Create);

        Assert.Contains("addon.7z", e.Message);
        Assert.DoesNotContain("other.zip", e.Message);
        Assert.Equal("downloads copy", File.ReadAllText(Path.Join(Downloads, "addon.7z")));
        Assert.Equal("cache copy", File.ReadAllText(Path.Join(Cache, "addon.7z")));
        Assert.Equal("other", File.ReadAllText(Path.Join(Cache, "other.zip")));
        Assert.False(File.Exists(Path.Join(Downloads, "other.zip")));
        Assert.Null(new DirectoryInfo(Downloads).LinkTarget);
        Assert.Empty(_powerShell.Build().Cmds);
    }

    [Fact]
    public void Identical_files_and_os_clutter_in_both_arent_conflicts()
    {
        _dir.WriteFile(Path.Join("gamma", "downloads", "addon.7z"), "same");
        _dir.WriteFile(Path.Join("cache", "addon.7z"), "same");
        _dir.WriteFile(Path.Join("gamma", "downloads", ".DS_Store"), "downloads view");
        _dir.WriteFile(Path.Join("cache", ".DS_Store"), "cache view");
        // same length, different bytes
        _dir.WriteFile(Path.Join("gamma", "downloads", "other.zip"), "abcd");
        _dir.WriteFile(Path.Join("cache", "other.zip"), "abce");

        var e = Assert.Throws<SymbolicLinkConflictException>(Create);

        Assert.Contains("other.zip", e.Message);
        Assert.DoesNotContain("addon.7z", e.Message);
        Assert.DoesNotContain(".DS_Store", e.Message);
        Assert.Equal(
            ["other.zip"],
            Directory.GetFileSystemEntries(Downloads).Select(Path.GetFileName)
        );
        Assert.Equal("same", File.ReadAllText(Path.Join(Cache, "addon.7z")));
        Assert.Equal("cache view", File.ReadAllText(Path.Join(Cache, ".DS_Store")));
    }

    [Fact]
    public void Links_once_the_conflicts_are_resolved()
    {
        _dir.WriteFile(Path.Join("gamma", "downloads", "addon.7z"), "downloads copy");
        _dir.WriteFile(Path.Join("cache", "addon.7z"), "cache copy");
        Assert.Throws<SymbolicLinkConflictException>(Create);

        File.Delete(Path.Join(Downloads, "addon.7z"));
        Create();

        AssertLinkedToCache();
        Assert.Equal("cache copy", File.ReadAllText(Path.Join(Cache, "addon.7z")));
    }

    [Fact]
    public void Leaves_the_folder_alone_when_it_is_the_target()
    {
        var archive = _dir.WriteFile(Path.Join("gamma", "downloads", "addon.7z"));

        CreateSymbolicLinkUtility.Create(
            Downloads,
            Downloads + Path.DirectorySeparatorChar,
            _powerShell
        );

        Assert.Null(new DirectoryInfo(Downloads).LinkTarget);
        Assert.True(File.Exists(archive));
        Assert.Empty(_powerShell.Build().Cmds);
    }

    [Fact]
    public void Refuses_a_target_inside_the_folder()
    {
        var archive = _dir.WriteFile(Path.Join("gamma", "downloads", "addon.7z"));
        var nestedCache = Path.Join(Downloads, "cache");

        var e = Assert.Throws<SymbolicLinkConflictException>(() =>
            CreateSymbolicLinkUtility.Create(Downloads, nestedCache, _powerShell)
        );

        Assert.Contains(nestedCache, e.Message);
        Assert.True(File.Exists(archive));
        Assert.Null(new DirectoryInfo(Downloads).LinkTarget);
    }
}
