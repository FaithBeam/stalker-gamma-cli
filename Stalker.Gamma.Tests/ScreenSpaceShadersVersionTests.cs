using System.Text;
using Stalker.Gamma.AnomalyEngines;

namespace Stalker.Gamma.Tests;

/// <summary>
/// An engine built for another update of Screen Space Shaders than the enabled one crashes when
/// it starts, so both are read to compare them
/// </summary>
public class ScreenSpaceShadersVersionTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    // neXt-Ray 0.3.0 and Modded Exes 2026.12.19
    [InlineData("Supports SSS UPDATE 24 - MT [ Release ]", 24)]
    // Modded Exes 2026.11.27
    [InlineData("Supports SSS UPDATE 23", 23)]
    [InlineData("Supports SSS UPDATE ", null)]
    [InlineData("an engine without SSS support", null)]
    public void Reads_the_update_the_exe_supports(string text, int? expected)
    {
        var exe = _dir.Join("AnomalyDX11AVX.exe");
        // surrounded by other bytes, as a string in an exe is
        File.WriteAllBytes(exe, [0x4D, 0x5A, 0, 0xFF, .. Encoding.ASCII.GetBytes(text), 0, 0x90]);

        Assert.Equal(expected, ScreenSpaceShadersVersion.GetSupportedUpdate(exe));
    }

    [Theory]
    [InlineData("190- Screen Space Shaders 24 - Ascii1457", 24)]
    [InlineData("190- Screen Space Shaders 23 - Ascii1457", 23)]
    [InlineData("Screen Space Shaders Update 23.5", 23)]
    [InlineData("Shaders cumulative pack for GAMMA", null)]
    [InlineData("Anomaly 1.5.3 Shaders Fix", null)]
    [InlineData("Mod Organizer's overwrite folder", null)]
    public void Reads_the_update_from_the_mods_name(string modName, int? expected) =>
        Assert.Equal(expected, ScreenSpaceShadersVersion.GetModUpdate(modName));
}
