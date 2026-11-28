using Serilog;
using Serilog.Core;
using Serilog.Events;
using stalker_gamma_cli.Commands;
using stalker_gamma_cli.Models;

namespace stalker_gamma_cli.Tests;

public sealed class PurgeShaderCacheTests : IDisposable
{
    private readonly string _anomaly = Path.Join(
        Path.GetTempPath(),
        "stalker-gamma-cli-tests",
        Guid.NewGuid().ToString("N")
    );
    private readonly List<string> _errors = [];

    public void Dispose()
    {
        if (Directory.Exists(_anomaly))
        {
            Directory.Delete(_anomaly, true);
        }
    }

    private AnomalyInstallCmd Cmd() =>
        new(
            new LoggerConfiguration().WriteTo.Sink(new ErrorSink(_errors)).CreateLogger(),
            new CliSettings { Profiles = [new CliProfile { Active = true, Anomaly = _anomaly }] },
            null!,
            null!,
            null!,
            null!
        );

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

        Assert.Equal(0, await Cmd().PurgeShaderCache());

        Assert.False(Directory.Exists(Path.Join(_anomaly, "appdata", "shaders_cache")));
    }

    [Fact]
    public async Task Succeeds_without_a_cache()
    {
        Directory.CreateDirectory(_anomaly);

        Assert.Equal(0, await Cmd().PurgeShaderCache());
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Fails_when_anomaly_is_missing()
    {
        Assert.Equal(1, await Cmd().PurgeShaderCache());
        Assert.Contains(_errors, x => x.Contains("not found"));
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
            exitCode = await Cmd().PurgeShaderCache();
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
        Assert.Contains(_errors, x => x.Contains("close the game"));
    }

    private sealed class ErrorSink(List<string> errors) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level >= LogEventLevel.Error)
            {
                errors.Add(logEvent.RenderMessage());
            }
        }
    }
}
