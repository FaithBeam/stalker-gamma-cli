using System.Text;
using stalker_gamma_cli.Commands;

namespace stalker_gamma_cli.Tests;

/// <summary>
/// Only the exes the engine installed are read for the Screen Space Shaders update they support
/// </summary>
public sealed class SupportedScreenSpaceShadersTests : IDisposable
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

    private void Write(string relativePath, string text)
    {
        var path = Path.Join(_anomaly, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0, .. Encoding.ASCII.GetBytes(text), 0]);
    }

    [Fact]
    public void Reads_the_installed_exes_that_say()
    {
        Write("bin/AnomalyDX11AVX.exe", "Supports SSS UPDATE 23");
        Write("bin/AnomalyDX8.exe", "no SSS here");
        Write("bin/sl.common.dll", "Supports SSS UPDATE 24");
        Write("db/mods/00_modded_exes_gamedata.db0", "Supports SSS UPDATE 24");

        var supported = AnomalyEngineCmd.GetSupportedScreenSpaceShaders(
            [
                "bin/AnomalyDX11AVX.exe",
                "bin/AnomalyDX8.exe",
                "bin/missing.exe",
                "bin/sl.common.dll",
                "db/mods/00_modded_exes_gamedata.db0",
            ],
            _anomaly
        );

        Assert.Equal([("AnomalyDX11AVX.exe", 23)], supported);
    }
}
