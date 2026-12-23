using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.AnomalyEngines;

/// <summary>
/// Which engine is in the Anomaly folder, recorded there by its install, or by
/// <see cref="AnomalyEngineIdentifier"/> for one that was installed another way. Installing another engine
/// moves the record into the backup with the files it replaces, so restoring puts it back too.
/// </summary>
/// <param name="Engine">Its id, e.g. next-ray, or its GitHub repo when it isn't a known one</param>
/// <param name="Tag">The release's tag, e.g. 2026.12.19 or v0.3.0</param>
/// <param name="Asset">The release's file that was installed</param>
/// <param name="InstalledAt">When it was installed, or null when it was identified later</param>
/// <param name="ExeSha256">
/// The SHA-256 of each of its exes, by their path inside the Anomaly folder with / separators. When
/// they don't match, something else replaced the engine since, e.g. a GAMMA update.
/// </param>
public sealed record InstalledAnomalyEngine(
    string Engine,
    string Tag,
    string Asset,
    DateTimeOffset? InstalledAt,
    Dictionary<string, string> ExeSha256
)
{
    /// <summary>
    /// The record's name in the Anomaly folder
    /// </summary>
    public const string FileName = ".installed-engine.json";

    /// <summary>
    /// Whether it's this release of the engine. GitHub's repo names ignore case, its tags don't.
    /// </summary>
    public bool IsRelease(AnomalyEngine engine, string tag) =>
        string.Equals(Engine, engine.Id, StringComparison.OrdinalIgnoreCase) && Tag == tag;

    /// <param name="files">The engine's files and where they go in the Anomaly folder</param>
    internal static async Task<InstalledAnomalyEngine> CreateAsync(
        AnomalyEngineRelease release,
        DateTimeOffset? installedAt,
        IEnumerable<(string Source, string Target)> files,
        CancellationToken cancellationToken
    )
    {
        var hashes = new Dictionary<string, string>();
        foreach (
            var (source, target) in files.Where(x =>
                x.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            hashes[target] = await HashAsync(source, cancellationToken);
        }
        return new InstalledAnomalyEngine(
            release.Engine.Id,
            release.Tag,
            release.AssetName,
            installedAt,
            hashes
        );
    }

    /// <summary>
    /// Writes the record into the folder, replacing the one there
    /// </summary>
    public Task WriteAsync(string dir, CancellationToken cancellationToken = default) =>
        File.WriteAllTextAsync(
            Path.Join(dir, FileName),
            JsonSerializer.Serialize(
                this,
                InstalledAnomalyEngineCtx.Default.InstalledAnomalyEngine
            ),
            cancellationToken
        );

    /// <param name="allowMissingExes">Whether it's still the installed engine when some of its exes were deleted, but none was replaced</param>
    /// <returns>The installed engine, or null when it isn't known: there's no readable record, or its exes were changed since</returns>
    /// <exception cref="IOException">The record or an exe couldn't be read</exception>
    /// <exception cref="UnauthorizedAccessException">The record or an exe couldn't be read</exception>
    public static async Task<InstalledAnomalyEngine?> ReadAsync(
        string anomalyDir,
        CancellationToken cancellationToken = default,
        bool allowMissingExes = false
    )
    {
        var path = Path.Join(anomalyDir, FileName);
        if (!File.Exists(path))
        {
            return null;
        }
        InstalledAnomalyEngine? installed;
        try
        {
            installed = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(path, cancellationToken),
                InstalledAnomalyEngineCtx.Default.InstalledAnomalyEngine
            );
        }
        catch (JsonException)
        {
            return null;
        }
        if (installed?.ExeSha256 is null)
        {
            return null;
        }

        foreach (var (exe, sha256) in installed.ExeSha256)
        {
            var exePath = Path.Join(anomalyDir, exe);
            if (!File.Exists(exePath))
            {
                if (allowMissingExes)
                {
                    continue;
                }
                return null;
            }
            if (await HashAsync(exePath, cancellationToken) != sha256)
            {
                return null;
            }
        }
        return installed;
    }

    private static Task<string> HashAsync(string path, CancellationToken cancellationToken) =>
        HashUtils.HashFile(path, HashAlgorithmName.SHA256, cancellationToken: cancellationToken);
}

[JsonSerializable(typeof(InstalledAnomalyEngine))]
[JsonSourceGenerationOptions(WriteIndented = true)]
public partial class InstalledAnomalyEngineCtx : JsonSerializerContext;
