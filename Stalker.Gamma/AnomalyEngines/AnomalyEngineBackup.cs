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
    /// The backup of what was there before any engine was installed, e.g. GAMMA's engine. Each
    /// install only backs up what it replaces, so it's put together from the backups of all of them.
    /// </summary>
    public const string OriginalFolderName = "original-engine";

    /// <summary>
    /// The original engine's backup, or null when there's none, e.g. after only one install, whose
    /// own backup is the original's
    /// </summary>
    public static string? FindOriginal(string backupsDir)
    {
        var dir = Path.Join(backupsDir, OriginalFolderName);
        return File.Exists(Path.Join(dir, ManifestFileName)) ? dir : null;
    }

    /// <summary>
    /// Whether the engine in the Anomaly folder was put there by an install the backups are from. If
    /// not, e.g. because a GAMMA update replaced it, what's there now is the original.
    /// </summary>
    public static async Task<bool> IsFromInstallAsync(
        string backupsDir,
        string anomalyDir,
        CancellationToken cancellationToken = default
    )
    {
        var installed = await InstalledAnomalyEngine.ReadAsync(
            anomalyDir,
            cancellationToken,
            allowMissingExes: true
        );
        return installed is not null
            && (
                installed.InstalledAt is not null
                // identified later, so it's either one of ours or the one GAMMA comes with
                || new[] { FindNewest(backupsDir), FindOriginal(backupsDir) }
                    .OfType<string>()
                    .Select(ReadManifest)
                    .Any(x => x?.Engine == installed.Engine && x.Tag == installed.Tag)
            );
    }

    /// <summary>
    /// Moves what's from the original engine in the backups older than <paramref name="newest"/>, or
    /// in all of them when it's null, into the original's backup, so they can be deleted
    /// </summary>
    public static async Task KeepOriginalAsync(
        string backupsDir,
        string? newest,
        CancellationToken cancellationToken = default
    )
    {
        foreach (
            var backup in Directory
                .EnumerateDirectories(backupsDir)
                .Where(x =>
                    IsBackupName(Path.GetFileName(x))
                    && (newest is null || Path.GetFileName(x) != Path.GetFileName(newest))
                )
                .OrderBy(x => Path.GetFileName(x), StringComparer.Ordinal)
                .ToList()
        )
        {
            var manifest =
                ReadManifest(backup) ?? new AnomalyEngineManifest("unknown", "unknown", "", [], []);
            var original = Path.Join(backupsDir, OriginalFolderName);
            var originalManifest = FindOriginal(backupsDir) is null ? null : ReadManifest(original);
            if (originalManifest is null)
            {
                if (IsOfInstalledEngine(backup))
                {
                    // the original's is already gone, so this can't be made into it
                    continue;
                }
                originalManifest = manifest with { Files = [], BackedUp = [] };
                CopyRecord(backup, original);
            }

            // Files an engine added aren't the original's. The ones it replaced are in it already.
            var engineFiles = originalManifest.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in GetFiles(backup).Where(x => x != InstalledAnomalyEngine.FileName))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = Path.Join(original, file);
                if (!engineFiles.Contains(file) && !File.Exists(destination))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Move(Path.Join(backup, file), destination);
                }
            }
            await WriteManifestAsync(
                original,
                originalManifest with
                {
                    Files = Union(originalManifest.Files, manifest.Files),
                    BackedUp = Union(originalManifest.BackedUp, manifest.BackedUp),
                },
                cancellationToken
            );
            DirUtils.NormalizePermissions(backup);
            Directory.Delete(backup, true);
        }

        static List<string> Union(List<string> a, List<string> b) =>
            a.Union(b, StringComparer.OrdinalIgnoreCase).ToList();

        // the original has a record when it was identified
        static void CopyRecord(string from, string to)
        {
            var record = Path.Join(from, InstalledAnomalyEngine.FileName);
            Directory.CreateDirectory(to);
            if (File.Exists(record))
            {
                File.Copy(record, Path.Join(to, InstalledAnomalyEngine.FileName), overwrite: true);
            }
        }
    }

    /// <summary>
    /// Makes the newest backup the original's, for when what it replaced isn't from an install: the
    /// previous original's is deleted, and so is the replaced engine's outdated record in the newest
    /// </summary>
    public static void StartNewOriginal(string backupsDir, string newest)
    {
        if (IsOfInstalledEngine(newest))
        {
            File.Delete(Path.Join(newest, InstalledAnomalyEngine.FileName));
        }
        if (FindOriginal(backupsDir) is { } original)
        {
            DirUtils.NormalizePermissions(original);
            Directory.Delete(original, true);
        }
    }

    /// <summary>
    /// Puts the Anomaly folder back as it was before any engine was installed: undoes the newest
    /// install, then the ones before it. Only the original's backup is left, since the newest one
    /// can't be restored on its own any more.
    /// </summary>
    /// <returns>What was restored from each backup, or null when there's no backup of the original</returns>
    public static async Task<List<AnomalyEngineRestoreResult>?> RestoreOriginalAsync(
        string backupsDir,
        string anomalyDir,
        CancellationToken cancellationToken = default
    )
    {
        var newest = FindNewest(backupsDir);
        var original = FindOriginal(backupsDir);
        if (original is null && (newest is null || IsOfInstalledEngine(newest)))
        {
            return null;
        }

        var results = new List<AnomalyEngineRestoreResult>();
        foreach (var backup in new[] { newest, original }.OfType<string>())
        {
            results.Add(await RestoreAsync(backup, anomalyDir, cancellationToken));
        }
        if (original is not null && newest is not null)
        {
            await KeepOriginalAsync(backupsDir, null, cancellationToken);
        }
        return results;
    }

    /// <summary>
    /// Whether what's in the backup is an engine that an install put there, not the original
    /// </summary>
    private static bool IsOfInstalledEngine(string backupDir)
    {
        var path = Path.Join(backupDir, InstalledAnomalyEngine.FileName);
        if (!File.Exists(path))
        {
            return false;
        }
        try
        {
            return JsonSerializer
                .Deserialize(
                    File.ReadAllText(path),
                    InstalledAnomalyEngineCtx.Default.InstalledAnomalyEngine
                )
                ?.InstalledAt
                is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// What Finder and Explorer put in a folder that's opened in them
    /// </summary>
    private static readonly string[] FileManagerFiles = [".DS_Store", "Thumbs.db", "desktop.ini"];

    /// <summary>
    /// The backed up files, by their path inside the Anomaly folder with / separators
    /// </summary>
    private static List<string> GetFiles(string backupDir) =>
        Directory
            .EnumerateFiles(backupDir, "*", SearchOption.AllDirectories)
            .Select(x =>
                Path.GetRelativePath(backupDir, x).Replace(Path.DirectorySeparatorChar, '/')
            )
            .Where(x =>
                x != ManifestFileName
                && !FileManagerFiles.Contains(Path.GetFileName(x), StringComparer.OrdinalIgnoreCase)
            )
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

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
        var backupFiles = GetFiles(backupDir);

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
