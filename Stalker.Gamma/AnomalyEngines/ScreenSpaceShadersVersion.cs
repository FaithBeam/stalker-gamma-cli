using System.Text.RegularExpressions;

namespace Stalker.Gamma.AnomalyEngines;

/// <summary>
/// Which update of Screen Space Shaders an engine is built for, and which one is installed. SSS
/// needs the engine to support its update: an engine built for an older one crashes as soon as
/// its renderer starts, which the game reports as an unhandled exception.
/// </summary>
public static partial class ScreenSpaceShadersVersion
{
    private static readonly byte[] Marker = "Supports SSS UPDATE "u8.ToArray();

    /// <summary>
    /// The update the exe says it supports, which it also writes to the game's log, e.g. 24 for
    /// "Supports SSS UPDATE 24 - MT [ Release ]"
    /// </summary>
    /// <returns>The update, or null when the exe doesn't say, e.g. an engine without SSS support</returns>
    /// <exception cref="IOException">The exe couldn't be read</exception>
    public static int? GetSupportedUpdate(string exePath)
    {
        var bytes = File.ReadAllBytes(exePath).AsSpan();
        var index = bytes.IndexOf(Marker);
        if (index < 0)
        {
            return null;
        }

        var rest = bytes[(index + Marker.Length)..];
        var update = 0;
        var digits = 0;
        while (digits < Math.Min(rest.Length, 4) && char.IsAsciiDigit((char)rest[digits]))
        {
            update = update * 10 + rest[digits] - '0';
            digits++;
        }
        return digits > 0 ? update : null;
    }

    /// <summary>
    /// The update a mod's name says it is, e.g. 24 for "190- Screen Space Shaders 24 - Ascii1457"
    /// </summary>
    /// <returns>The update, or null when it isn't Screen Space Shaders</returns>
    public static int? GetModUpdate(string modName) =>
        ModName().Match(modName) is { Success: true } match
        && int.TryParse(match.Groups[1].Value, out var update)
            ? update
            : null;

    [GeneratedRegex(@"\bScreen\s*Space\s*Shaders\s*(?:Update\s*)?(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ModName();
}
