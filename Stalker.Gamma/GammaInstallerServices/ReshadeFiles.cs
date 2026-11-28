using System.Collections.Frozen;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.GammaInstallerServices;

/// <summary>
/// ReShade's files in Anomaly's bin folder
/// </summary>
public static class ReshadeFiles
{
    /// <summary>
    /// The names GAMMA's ReShade dll is installed under. They aren't part of Anomaly, but other dll
    /// wrappers such as DXVK use the same names.
    /// </summary>
    public static readonly FrozenSet<string> Dlls = new[] { "dxgi.dll", "d3d9.dll" }.ToFrozenSet(
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>
    /// ReShade's dlls and the configs, presets and logs it writes beside them. Old versions name
    /// the log after the dll. d3d11.dll is left alone even though ReShade can be installed as it,
    /// since it's more likely to be DXVK's.
    /// </summary>
    public static readonly FrozenSet<string> Files = (
        (string[])
            [
                .. Dlls,
                "dxgi.log",
                "d3d9.log",
                "ReShade.ini",
                "ReShade.log",
                "ReShadePreset.ini",
                "G.A.M.M.A.Reshade.ini",
            ]
    ).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public const string ShadersDir = "reshade-shaders";

    /// <param name="Deleted">The files and folders that were deleted</param>
    /// <param name="Failed">The files and folders that couldn't be deleted, e.g. because the game has them open</param>
    public sealed record DeleteResult(
        IReadOnlyList<string> Deleted,
        IReadOnlyList<(string Path, Exception Error)> Failed
    );

    /// <summary>
    /// Deletes <see cref="Files"/> and the <see cref="ShadersDir"/> folder, ignoring case and
    /// read-only attributes. A file that can't be deleted doesn't stop the rest from being deleted.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException"><paramref name="anomalyBinPath"/> doesn't exist</exception>
    public static DeleteResult Delete(string anomalyBinPath)
    {
        var bin = new DirectoryInfo(anomalyBinPath);
        var deleted = new List<string>();
        var failed = new List<(string, Exception)>();

        // Read the listings up front instead of enumerating the folder while deleting from it
        foreach (var file in bin.GetFiles().Where(x => Files.Contains(x.Name)))
        {
            TryDelete(
                file.FullName,
                () =>
                {
                    file.IsReadOnly = false;
                    file.Delete();
                }
            );
        }
        foreach (
            var dir in bin.GetDirectories()
                .Where(x => x.Name.Equals(ShadersDir, StringComparison.OrdinalIgnoreCase))
        )
        {
            TryDelete(
                dir.FullName,
                () =>
                {
                    DirUtils.NormalizePermissions(dir.FullName);
                    dir.Delete(true);
                }
            );
        }

        return new DeleteResult(deleted, failed);

        void TryDelete(string path, Action delete)
        {
            try
            {
                delete();
                deleted.Add(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((path, e));
            }
        }
    }

    /// <summary>
    /// Deletes ReShade's <see cref="Dlls"/>, which would break the game after an install
    /// </summary>
    internal static void DeleteDlls(string anomalyBinPath)
    {
        foreach (var dll in Dlls)
        {
            var path = Path.Join(anomalyBinPath, dll);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
