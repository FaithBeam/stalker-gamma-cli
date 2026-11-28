using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.GammaInstallerServices;

/// <summary>
/// Anomaly's compiled shaders, which it rebuilds when they're missing. Stale ones break the game
/// after an install.
/// </summary>
public static class ShaderCache
{
    public static string GetPath(string anomalyPath) =>
        Path.Join(anomalyPath, "appdata", "shaders_cache");

    /// <summary>
    /// Deletes the shader cache folder, ignoring read-only attributes
    /// </summary>
    /// <returns>Whether there was a shader cache to delete</returns>
    /// <exception cref="IOException">A file couldn't be deleted, e.g. because the game has it open</exception>
    /// <exception cref="UnauthorizedAccessException">A file couldn't be deleted</exception>
    public static bool Delete(string anomalyPath)
    {
        var path = GetPath(anomalyPath);
        if (!Directory.Exists(path))
        {
            return false;
        }

        DirUtils.NormalizePermissions(path);
        Directory.Delete(path, true);
        return true;
    }
}
