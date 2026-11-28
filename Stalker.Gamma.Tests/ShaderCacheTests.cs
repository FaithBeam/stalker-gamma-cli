using Stalker.Gamma.GammaInstallerServices;

namespace Stalker.Gamma.Tests;

public class ShaderCacheTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Deletes_the_whole_cache_and_keeps_the_rest_of_appdata()
    {
        _dir.WriteFile("appdata/shaders_cache/r4/a.bin");
        // the installer used to only delete dotfiles at the top of the cache
        _dir.WriteFile("appdata/shaders_cache/top.bin");
        var userLtx = _dir.WriteFile("appdata/user.ltx");

        Assert.True(ShaderCache.Delete(_dir.Path));

        Assert.False(Directory.Exists(_dir.Join("appdata/shaders_cache")));
        Assert.True(File.Exists(userLtx));
    }

    [Fact]
    public void Deletes_read_only_files()
    {
        var shader = _dir.WriteFile("appdata/shaders_cache/r4/a.bin");
        File.SetAttributes(shader, FileAttributes.ReadOnly);

        Assert.True(ShaderCache.Delete(_dir.Path));

        Assert.False(Directory.Exists(_dir.Join("appdata/shaders_cache")));
    }

    [Fact]
    public void Returns_false_without_a_cache()
    {
        _dir.WriteFile("appdata/user.ltx");

        Assert.False(ShaderCache.Delete(_dir.Path));
    }
}
