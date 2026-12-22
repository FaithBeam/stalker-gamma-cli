using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.AnomalyEngines;

/// <summary>
/// What an install put in the Anomaly folder, saved in its backup so restoring can remove the
/// files the engine added as well as put back the ones it replaced
/// </summary>
/// <param name="Files">The engine's files, by their path inside the Anomaly folder with / separators</param>
/// <param name="BackedUp">What was moved into the backup, by its path inside the Anomaly folder with / separators</param>
public sealed record AnomalyEngineManifest(
    string Engine,
    string Tag,
    string Asset,
    List<string> Files,
    List<string> BackedUp
);

[JsonSerializable(typeof(AnomalyEngineManifest))]
[JsonSourceGenerationOptions(WriteIndented = true)]
public partial class AnomalyEngineManifestCtx : JsonSerializerContext;

/// <param name="Restored">The files put back, by their path inside the Anomaly folder with / separators</param>
/// <param name="Removed">The files the engine added that were deleted</param>
/// <param name="Manifest">What the install recorded, or null for a backup made before installs recorded it, whose added files are left alone</param>
public sealed record AnomalyEngineRestoreResult(
    List<string> Restored,
    List<string> Removed,
    AnomalyEngineManifest? Manifest
);

/// <summary>
/// The backups anomaly engine install makes of what an engine replaces, one folder per install
/// named after when it was made, e.g. 2026-12-20_10-02-46_modded-exes_2026.12.19
/// </summary>
public static partial class AnomalyEngineBackup
{
    /// <summary>
    /// The file in a backup folder that records the install. It isn't put back.
    /// </summary>
    public const string ManifestFileName = ".engine-install.json";

    /// <summary>
    /// Whether the folder name is one a backup has
    /// </summary>
    public static bool IsBackupName(string folderName) => BackupName().IsMatch(folderName);

    /// <summary>
    /// The newest backup in the folder, or null when it has none
    /// </summary>
    public static string? FindNewest(string backupsDir) =>
        Directory.Exists(backupsDir)
            ? Directory
                .EnumerateDirectories(backupsDir)
                .Where(x => IsBackupName(Path.GetFileName(x)))
                // the name starts with when it was made
                .MaxBy(x => Path.GetFileName(x), StringComparer.Ordinal)
            : null;

    public static async Task WriteManifestAsync(
        string backupDir,
        AnomalyEngineManifest manifest,
        CancellationToken cancellationToken = default
    )
    {
        Directory.CreateDirectory(backupDir);
        await File.WriteAllTextAsync(
            Path.Join(backupDir, ManifestFileName),
            JsonSerializer.Serialize(
                manifest,
                AnomalyEngineManifestCtx.Default.AnomalyEngineManifest
            ),
            cancellationToken
        );
    }

    /// <returns>The manifest, or null when the backup has none or it can't be read</returns>
    public static AnomalyEngineManifest? ReadManifest(string backupDir)
    {
        var path = Path.Join(backupDir, ManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(
                File.ReadAllText(path),
                AnomalyEngineManifestCtx.Default.AnomalyEngineManifest
            );
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Puts the Anomaly folder back as it was before the backup's install: the files the engine
    /// added are deleted, and the backup's files are copied back and checked against it. The
    /// backup is kept, so it can be restored again, e.g. after a failure.
    /// </summary>
    /// <exception cref="IOException">A file couldn't be deleted or copied, e.g. because the game is running</exception>
    /// <exception cref="AnomalyEngineException">A copied file doesn't match the backup's</exception>
    public static async Task<AnomalyEngineRestoreResult> RestoreAsync(
        string backupDir,
        string anomalyDir,
        CancellationToken cancellationToken = default
    )
    {
        var manifest = ReadManifest(backupDir);
        var backupFiles = Directory
            .EnumerateFiles(backupDir, "*", SearchOption.AllDirectories)
            .Select(x =>
                Path.GetRelativePath(backupDir, x).Replace(Path.DirectorySeparatorChar, '/')
            )
            .Where(x => x != ManifestFileName)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // what the engine added, that wasn't there to back up
        var removed = new List<string>();
        var inBackup = backupFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest?.Files ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Join(anomalyDir, file);
            if (!inBackup.Contains(file) && File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                removed.Add(file);
                DeleteEmptyParents(path, anomalyDir);
            }
        }

        // it's of the engine that's being replaced. The backup has the one from before, if any.
        var record = Path.Join(anomalyDir, InstalledAnomalyEngine.FileName);
        if (File.Exists(record))
        {
            File.SetAttributes(record, FileAttributes.Normal);
            File.Delete(record);
        }

        foreach (var file in backupFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.Join(backupDir, file);
            var destination = Path.Join(anomalyDir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination))
            {
                File.SetAttributes(destination, FileAttributes.Normal);
            }
            File.Copy(source, destination, overwrite: true);
            if (!await SameContentsAsync(source, destination, cancellationToken))
            {
                throw new AnomalyEngineException(
                    $"{destination} doesn't match {source} after copying it. Run anomaly engine restore again"
                );
            }
        }
        return new AnomalyEngineRestoreResult(
            backupFiles.Where(x => x != InstalledAnomalyEngine.FileName).ToList(),
            removed,
            manifest
        );
    }

    /// <summary>
    /// Deletes the file's folders that it leaves empty, up to the Anomaly folder
    /// </summary>
    private static void DeleteEmptyParents(string file, string anomalyDir)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(anomalyDir));
        for (
            var dir = Path.GetDirectoryName(Path.GetFullPath(file));
            dir is not null
                && dir.Length > root.Length
                && dir.StartsWith(root, StringComparison.Ordinal)
                && !Directory.EnumerateFileSystemEntries(dir).Any();
            dir = Path.GetDirectoryName(dir)
        )
        {
            Directory.Delete(dir);
        }
    }

    private static async Task<bool> SameContentsAsync(
        string a,
        string b,
        CancellationToken cancellationToken
    )
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length)
        {
            return false;
        }
        var hashA = await HashUtils.HashFile(
            a,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            cancellationToken: cancellationToken
        );
        var hashB = await HashUtils.HashFile(
            b,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            cancellationToken: cancellationToken
        );
        return hashA == hashB;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}_")]
    private static partial Regex BackupName();
}
