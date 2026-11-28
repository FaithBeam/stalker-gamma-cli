using Stalker.Gamma.GammaInstallerServices;

namespace Stalker.Gamma.Tests;

public class ReshadeFilesTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Deletes_reshade_ignoring_case_and_keeps_anomaly()
    {
        var dxgi = _dir.WriteFile("bin/DXGI.dll");
        var ini = _dir.WriteFile("bin/reshade.INI");
        var preset = _dir.WriteFile("bin/G.A.M.M.A.Reshade.ini");
        var shader = _dir.WriteFile("bin/Reshade-Shaders/Shaders/a.fx");
        var exe = _dir.WriteFile("bin/AnomalyDX11.exe");
        var compiler = _dir.WriteFile("bin/d3dcompiler_47.dll");
        var d3d11 = _dir.WriteFile("bin/d3d11.dll");
        var nested = _dir.WriteFile("bin/other/dxgi.dll");

        var result = ReshadeFiles.Delete(_dir.Join("bin"));

        Assert.Empty(result.Failed);
        Assert.Equal(4, result.Deleted.Count);
        Assert.False(File.Exists(dxgi));
        Assert.False(File.Exists(ini));
        Assert.False(File.Exists(preset));
        Assert.False(File.Exists(shader));
        Assert.False(Directory.Exists(_dir.Join("bin/Reshade-Shaders")));
        Assert.True(File.Exists(exe));
        Assert.True(File.Exists(compiler));
        Assert.True(File.Exists(d3d11));
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Deletes_read_only_files()
    {
        var dll = _dir.WriteFile("bin/d3d9.dll");
        var shader = _dir.WriteFile("bin/reshade-shaders/a.fx");
        File.SetAttributes(dll, FileAttributes.ReadOnly);
        File.SetAttributes(shader, FileAttributes.ReadOnly);

        var result = ReshadeFiles.Delete(_dir.Join("bin"));

        Assert.Empty(result.Failed);
        Assert.False(File.Exists(dll));
        Assert.False(Directory.Exists(_dir.Join("bin/reshade-shaders")));
    }

    [Fact]
    public void Finds_nothing_in_a_bin_without_reshade()
    {
        _dir.WriteFile("bin/AnomalyDX11.exe");

        var result = ReshadeFiles.Delete(_dir.Join("bin"));

        Assert.Empty(result.Deleted);
        Assert.Empty(result.Failed);
    }

    [Fact]
    public void Keeps_going_when_a_file_cant_be_deleted()
    {
        // as the results have them, with the platform's separators
        var dxgi = Path.GetFullPath(_dir.WriteFile("bin/dxgi.dll"));
        var d3d9 = Path.GetFullPath(_dir.WriteFile("bin/d3d9.dll"));
        var bin = _dir.Join("bin");
        FileStream? locked = null;
        if (OperatingSystem.IsWindows())
        {
            // like the game holding its dll open
            locked = new FileStream(dxgi, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        else
        {
            // unix only refuses to delete a file when its folder isn't writable, so nothing in it
            // can be deleted
            File.SetUnixFileMode(bin, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        ReshadeFiles.DeleteResult result;
        try
        {
            result = ReshadeFiles.Delete(bin);
        }
        finally
        {
            locked?.Dispose();
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    bin,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                );
            }
        }

        Assert.Contains(result.Failed, x => x.Path == dxgi);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal([d3d9], result.Deleted);
            Assert.False(File.Exists(d3d9));
        }
        else
        {
            Assert.Equal(2, result.Failed.Count);
            Assert.Empty(result.Deleted);
        }
        Assert.True(File.Exists(dxgi));
    }

    [Fact]
    public void Missing_bin_throws()
    {
        Assert.Throws<DirectoryNotFoundException>(() => ReshadeFiles.Delete(_dir.Join("bin")));
    }
}
