namespace stalker_gamma_cli.Tests;

public sealed class PurgeShaderCacheTests : IDisposable
{
    private readonly string _anomaly = Path.Join(
        Path.GetTempPath(),
        "stalker-gamma-cli-tests",
        Guid.NewGuid().ToString("N")
    );

    public void Dispose()
    {
        if (Directory.Exists(_anomaly))
        {
            Directory.Delete(_anomaly, true);
        }
    }

    private readonly AnomalyCmdTestHelper _helper;

    public PurgeShaderCacheTests() => _helper = new AnomalyCmdTestHelper(_anomaly);

    private string WriteShader()
    {
        var shader = Path.Join(_anomaly, "appdata", "shaders_cache", "r4", "a.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(shader)!);
        File.WriteAllText(shader, "shader");
        return shader;
    }

    [Fact]
    public async Task Deletes_the_cache()
    {
        WriteShader();

        Assert.Equal(0, await _helper.Create().PurgeShaderCache());

        Assert.False(Directory.Exists(Path.Join(_anomaly, "appdata", "shaders_cache")));
    }

    [Fact]
    public async Task Succeeds_without_a_cache()
    {
        Directory.CreateDirectory(_anomaly);

        Assert.Equal(0, await _helper.Create().PurgeShaderCache());
        Assert.Empty(_helper.Errors);
    }

    [Fact]
    public async Task Fails_when_anomaly_is_missing()
    {
        Assert.Equal(1, await _helper.Create().PurgeShaderCache());
        Assert.Contains(_helper.Errors, x => x.Contains("not found"));
    }

    [Fact]
    public async Task Fails_with_a_message_when_a_file_cant_be_deleted()
    {
        var shader = WriteShader();
        var appData = Path.Join(_anomaly, "appdata");
        FileStream? locked = null;
        if (OperatingSystem.IsWindows())
        {
            // like the game holding its shaders open
            locked = new FileStream(shader, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        else
        {
            // unix only refuses to delete something when its folder isn't writable. Deleting makes
            // the folders in the cache writable first, so the cache can't be removed from appdata
            File.SetUnixFileMode(appData, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        int exitCode;
        try
        {
            exitCode = await _helper.Create().PurgeShaderCache();
        }
        finally
        {
            locked?.Dispose();
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    appData,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                );
            }
        }

        Assert.Equal(1, exitCode);
        Assert.Contains(_helper.Errors, x => x.Contains("close the game"));
    }
}
