using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.AnomalyEngines;

/// <param name="Tag">The release's tag, e.g. 2026.12.19 or v0.3.0</param>
/// <param name="AssetName">The archive's name, e.g. neXt-Ray-0.3.0.zip</param>
/// <param name="Sha256">The archive's SHA-256 in lowercase hex, when GitHub has it</param>
public sealed record AnomalyEngineRelease(
    AnomalyEngine Engine,
    string Tag,
    string AssetName,
    string Url,
    long Size,
    string? Sha256
);

/// <param name="Tag">What's passed to install it, e.g. v0.3.0</param>
/// <param name="Name">The release's title, e.g. neXt-Ray 0.3.0 (GAMMA 0.9.5.1)</param>
/// <param name="Latest">Whether it's GitHub's latest release, which is installed without a tag</param>
/// <param name="Asset">The archive that's installed without --asset, or null when there's none or more than one</param>
/// <param name="AssetError">Why there's no <paramref name="Asset"/></param>
public sealed record AnomalyEngineVersion(
    string Tag,
    string? Name,
    DateTimeOffset? PublishedAt,
    bool Prerelease,
    bool Latest,
    string? Asset,
    string? AssetError
)
{
    /// <summary>
    /// All of its engine archives, including the test builds that are only installed with --asset
    /// </summary>
    public IReadOnlyList<AnomalyEngineRelease> Archives { get; init; } = [];
}

/// <param name="Files">The engine's files, by their path inside the Anomaly folder with / separators</param>
/// <param name="BackedUp">What was moved into <paramref name="BackupDir"/>, by its path inside the Anomaly folder with / separators</param>
/// <param name="BackupDir">Where the files the engine replaced are, or null when it replaced none</param>
public sealed record AnomalyEngineInstallResult(
    IReadOnlyList<string> Files,
    IReadOnlyList<string> BackedUp,
    string? BackupDir
);

/// <summary>
/// Downloads an engine's release from GitHub and extracts it into the Anomaly folder, moving the
/// files it replaces into a backup folder first
/// </summary>
public class AnomalyEngineInstaller(
    IHttpClientFactory hcf,
    ArchiveService archiveService,
    GammaProgress gammaProgress
)
{
    internal const string StagingFolderName = ".engine.extracting";

    private static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];

    /// <summary>
    /// Asks GitHub's API for the release and picks its archive
    /// </summary>
    /// <param name="tag">The release's tag, or null for the latest release. A tag that isn't found is tried with a v in front too, so 0.3.0 finds v0.3.0.</param>
    /// <param name="assetName">The archive to download, or null to pick the one that isn't debug symbols or a test build</param>
    /// <exception cref="AnomalyEngineException">There's no such release or archive, or GitHub couldn't be asked</exception>
    public async Task<AnomalyEngineRelease> GetReleaseAsync(
        AnomalyEngine engine,
        string? tag = null,
        string? assetName = null,
        CancellationToken cancellationToken = default
    )
    {
        tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        var hc = hcf.CreateClient("dlAddon");
        string[] tags = tag switch
        {
            null => [],
            _ when tag.StartsWith('v') => [tag],
            _ => [tag, $"v{tag}"],
        };
        var urls = tag is null
            ? [$"https://api.github.com/repos/{engine.Repo}/releases/latest"]
            : tags.Select(x =>
                    $"https://api.github.com/repos/{engine.Repo}/releases/tags/{Uri.EscapeDataString(x)}"
                )
                .ToArray();

        GitHubRelease? release = null;
        foreach (var url in urls)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await hc.SendAsync(request, cancellationToken);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    continue;
                }
                response.EnsureSuccessStatusCode();
                release = await JsonSerializer.DeserializeAsync(
                    await response.Content.ReadAsStreamAsync(cancellationToken),
                    GitHubReleaseCtx.Default.GitHubRelease,
                    cancellationToken
                );
                break;
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AnomalyEngineException(
                    $"""
                    Couldn't get {engine.Name}'s release from GitHub
                    Url: {url}
                    Exception Message: {e.Message}
                    """,
                    e
                );
            }
        }

        if (release is null)
        {
            throw new AnomalyEngineException(
                tag is null
                    ? $"{engine.Label} has no releases, or only pre-releases, which aren't installed without a tag. List them with anomaly engine versions --engine {engine.Id} and install one with --tag"
                    : $"{engine.Label} has no release {tag}, see https://github.com/{engine.Repo}/releases"
            );
        }

        var releaseTag = release.TagName ?? tag ?? "latest";
        var asset = SelectAsset(
            release.Assets ?? [],
            assetName,
            $"{engine.Name}'s release {releaseTag}"
        );
        return ToRelease(engine, releaseTag, asset);
    }

    private static AnomalyEngineRelease ToRelease(
        AnomalyEngine engine,
        string tag,
        GitHubReleaseAsset asset
    ) =>
        new(
            engine,
            tag,
            asset.Name!,
            asset.BrowserDownloadUrl!,
            asset.Size,
            asset.Digest is { } digest
            && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest["sha256:".Length..].ToLowerInvariant()
                : null
        );

    /// <summary>
    /// The engine's newest releases, newest first, with the archive
    /// <see cref="GetReleaseAsync"/> would pick from each
    /// </summary>
    /// <param name="count">How many, at most 100, which is all GitHub returns at once</param>
    /// <exception cref="AnomalyEngineException">GitHub couldn't be asked</exception>
    public async Task<List<AnomalyEngineVersion>> ListReleasesAsync(
        AnomalyEngine engine,
        int count = 10,
        CancellationToken cancellationToken = default
    )
    {
        var url =
            $"https://api.github.com/repos/{engine.Repo}/releases?per_page={Math.Clamp(count, 1, 100)}";
        List<GitHubRelease>? releases;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await hcf.CreateClient("dlAddon")
                .SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new AnomalyEngineException(
                    $"{engine.Repo} isn't a GitHub repo, or it's private"
                );
            }
            response.EnsureSuccessStatusCode();
            releases = await JsonSerializer.DeserializeAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                GitHubReleaseCtx.Default.ListGitHubRelease,
                cancellationToken
            );
        }
        catch (Exception e)
            when (e is not AnomalyEngineException && !cancellationToken.IsCancellationRequested)
        {
            throw new AnomalyEngineException(
                $"""
                Couldn't get {engine.Name}'s releases from GitHub
                Url: {url}
                Exception Message: {e.Message}
                """,
                e
            );
        }

        var published = (releases ?? [])
            .Where(x => !x.Draft && !string.IsNullOrWhiteSpace(x.TagName))
            .ToList();
        // what GitHub's latest release is, and so what's installed without a tag
        var latest = published
            .Where(x => !x.Prerelease)
            .MaxBy(x => x.PublishedAt ?? DateTimeOffset.MinValue);
        return published
            .Select(x =>
            {
                string? asset = null;
                string? assetError = null;
                try
                {
                    asset = SelectAsset(x.Assets ?? [], null, "This release").Name;
                }
                catch (AnomalyEngineException e)
                {
                    assetError = e.Message;
                }
                return new AnomalyEngineVersion(
                    x.TagName!,
                    x.Name,
                    x.PublishedAt,
                    x.Prerelease,
                    ReferenceEquals(x, latest),
                    asset,
                    assetError
                )
                {
                    Archives = GetArchives(x.Assets ?? [])
                        .Select(a => ToRelease(engine, x.TagName!, a))
                        .ToList(),
                };
            })
            .ToList();
    }

    /// <summary>
    /// The archive named <paramref name="assetName"/>, or without a name the only archive that
    /// isn't debug symbols (pdb) or a test build, preferring a test build to nothing
    /// </summary>
    /// <param name="release">The release, for messages</param>
    /// <exception cref="AnomalyEngineException">There's no such archive, or more than one</exception>
    public static GitHubReleaseAsset SelectAsset(
        IReadOnlyList<GitHubReleaseAsset> assets,
        string? assetName,
        string release
    )
    {
        var downloadable = GetDownloadable(assets).ToList();
        var names =
            downloadable.Count == 0 ? "none" : string.Join(", ", downloadable.Select(x => x.Name));

        if (!string.IsNullOrWhiteSpace(assetName))
        {
            return downloadable.FirstOrDefault(x =>
                    string.Equals(x.Name, assetName.Trim(), StringComparison.OrdinalIgnoreCase)
                )
                ?? throw new AnomalyEngineException(
                    $"{release} has no {assetName}. Its files: {names}"
                );
        }

        var archives = GetArchives(assets);
        var stable = archives.Where(x => !HasWord(x.Name!, "test")).ToList();
        if (stable.Count > 0)
        {
            archives = stable;
        }
        return archives switch
        {
            [var only] => only,
            [] => throw new AnomalyEngineException(
                $"{release} has no engine archive. Its files: {names}"
            ),
            _ => throw new AnomalyEngineException(
                $"{release} has more than one engine archive, choose one with --asset: {string.Join(", ", archives.Select(x => x.Name))}"
            ),
        };
    }

    private static IEnumerable<GitHubReleaseAsset> GetDownloadable(
        IEnumerable<GitHubReleaseAsset> assets
    ) =>
        assets.Where(x =>
            !string.IsNullOrWhiteSpace(x.Name) && !string.IsNullOrWhiteSpace(x.BrowserDownloadUrl)
        );

    /// <summary>
    /// The archives that aren't debug symbols
    /// </summary>
    private static List<GitHubReleaseAsset> GetArchives(IEnumerable<GitHubReleaseAsset> assets) =>
        GetDownloadable(assets)
            .Where(x =>
                ArchiveExtensions.Contains(
                    Path.GetExtension(x.Name!),
                    StringComparer.OrdinalIgnoreCase
                ) && !HasWord(x.Name!, "pdb")
            )
            .ToList();

    // e.g. pdb in STALKER-Anomaly-modded-exes_DX11_mt_pdb.zip, but not in a word like update
    private static bool HasWord(string name, string word) =>
        Regex
            .Split(Path.GetFileNameWithoutExtension(name), "[^A-Za-z0-9]+")
            .Contains(word, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where the release's archive is kept in the cache
    /// </summary>
    public static string GetArchivePath(string cacheDir, AnomalyEngineRelease release) =>
        Path.Join(
            cacheDir,
            "engines",
            ToFileName(release.Engine.Repo),
            ToFileName(release.Tag),
            ToFileName(release.AssetName)
        );

    private static string ToFileName(string value) =>
        string.Concat(
            value.Select(c =>
                Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c
            )
        );

    /// <summary>
    /// Downloads the release's archive into the cache, unless it's already there
    /// </summary>
    /// <returns>The archive's path</returns>
    /// <exception cref="AnomalyEngineException">It couldn't be downloaded, or isn't what GitHub says it is</exception>
    public async Task<string> DownloadAsync(
        AnomalyEngineRelease release,
        string cacheDir,
        CancellationToken cancellationToken = default
    )
    {
        var archivePath = GetArchivePath(cacheDir, release);
        if (await IsCompleteAsync(archivePath, release, cancellationToken))
        {
            return archivePath;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        try
        {
            await DownloadFileFast.DownloadAsync(
                hcf.CreateClient("dlAddon"),
                release.Url,
                archivePath,
                onProgress: p =>
                    OnProgress(release, GammaProgressType.Download, p.Percent, archivePath, p),
                cancellationToken,
                resumeIfUnchanged: true
            );
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnomalyEngineException(
                $"""
                Error downloading {release.Engine.Name} {release.Tag}
                Url: {release.Url}
                Exception Message: {e.Message}
                """,
                e
            );
        }

        if (!await IsCompleteAsync(archivePath, release, cancellationToken))
        {
            File.Delete(archivePath);
            throw new AnomalyEngineException(
                $"The downloaded {release.AssetName} doesn't match the size and SHA-256 GitHub has for it, try again. Url: {release.Url}"
            );
        }
        return archivePath;
    }

    /// <summary>
    /// Whether the archive is there and matches GitHub's size and, when GitHub has it, SHA-256
    /// </summary>
    private static async Task<bool> IsCompleteAsync(
        string archivePath,
        AnomalyEngineRelease release,
        CancellationToken cancellationToken
    ) =>
        new FileInfo(archivePath) is { Exists: true } file
        && (release.Size <= 0 || file.Length == release.Size)
        && (
            release.Sha256 is null
            || await HashUtils.HashFile(
                archivePath,
                HashAlgorithmName.SHA256,
                cancellationToken: cancellationToken
            ) == release.Sha256
        );

    /// <summary>
    /// Extracts the archive into the Anomaly folder. The engine's
    /// <see cref="AnomalyEngine.MoveAside"/> paths and the files it replaces are moved into
    /// <paramref name="backupDir"/> first. If anything fails, they're put back. Which engine it is
    /// is recorded in the Anomaly folder, see <see cref="InstalledAnomalyEngine"/>.
    /// </summary>
    /// <param name="backupDir">A folder that doesn't exist yet. It's only left behind when something was moved into it.</param>
    /// <exception cref="AnomalyEngineException">The archive isn't an engine, or the files it replaced couldn't be put back after a failure</exception>
    /// <exception cref="IOException">A file couldn't be moved, e.g. because the game is running</exception>
    public async Task<AnomalyEngineInstallResult> InstallAsync(
        AnomalyEngineRelease release,
        string archivePath,
        string anomalyDir,
        string backupDir,
        CancellationToken cancellationToken = default
    )
    {
        var engine = release.Engine;
        // extracted inside the Anomaly folder so the files are moved, not copied, into it
        var stagingDir = Path.Join(anomalyDir, StagingFolderName);
        DeleteDirectory(stagingDir);
        try
        {
            await archiveService.ExtractAsync(
                archivePath,
                stagingDir,
                pct => OnProgress(release, GammaProgressType.Extract, pct, archivePath),
                cancellationToken
            );
            var engineFiles =
                GetEngineFiles(stagingDir)
                ?? throw new AnomalyEngineException(
                    $"{release.AssetName} has no bin folder or exe, so it isn't an engine that's extracted into the Anomaly folder. Choose another file of the release with --asset"
                );
            var files = engineFiles.Select(x => x.Target).ToList();
            var stagedRecord = Path.Join(stagingDir, InstalledAnomalyEngine.FileName);
            var installed = await InstalledAnomalyEngine.CreateAsync(
                release,
                DateTimeOffset.UtcNow,
                engineFiles,
                cancellationToken
            );
            await installed.WriteAsync(stagingDir, cancellationToken);

            var moves = new List<(string From, string To)>();
            var backedUp = new List<string>();
            try
            {
                foreach (var aside in engine.MoveAside)
                {
                    var path = Path.Join(anomalyDir, aside);
                    if (Directory.Exists(path))
                    {
                        foreach (
                            var file in Directory.EnumerateFiles(
                                path,
                                "*",
                                SearchOption.AllDirectories
                            )
                        )
                        {
                            Move(
                                file,
                                Path.Join(backupDir, aside, Path.GetRelativePath(path, file))
                            );
                        }
                        DeleteDirectory(path);
                        backedUp.Add(aside);
                    }
                    else if (File.Exists(path))
                    {
                        Move(path, Path.Join(backupDir, aside));
                        backedUp.Add(aside);
                    }
                }

                foreach (var file in files)
                {
                    var path = Path.Join(anomalyDir, file);
                    if (File.Exists(path))
                    {
                        Move(path, Path.Join(backupDir, file));
                        backedUp.Add(file);
                    }
                }

                foreach (var (source, target) in engineFiles)
                {
                    Move(source, Path.Join(anomalyDir, target));
                }

                // the replaced engine's record goes with its files, so restoring puts it back
                var record = Path.Join(anomalyDir, InstalledAnomalyEngine.FileName);
                if (File.Exists(record))
                {
                    Move(record, Path.Join(backupDir, InstalledAnomalyEngine.FileName));
                }
                Move(stagedRecord, record);
            }
            catch (Exception e)
            {
                var notPutBack = Rollback(moves);
                if (notPutBack.Count > 0)
                {
                    throw new AnomalyEngineException(
                        $"Couldn't install {engine.Name}: {e.Message}. The files it replaced couldn't all be put back, put them back from {backupDir} yourself: {string.Join(", ", notPutBack)}",
                        e
                    );
                }
                throw;
            }

            gammaProgress.IncrementCompletedMods(engine.Name);
            return new AnomalyEngineInstallResult(
                files,
                backedUp,
                backedUp.Count > 0 ? backupDir : null
            );

            void Move(string from, string to)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to);
                moves.Add((from, to));
            }
        }
        finally
        {
            DeleteDirectory(stagingDir);
            DeleteEmptyDirectories(backupDir);
        }
    }

    /// <summary>
    /// Moves the files back, newest first
    /// </summary>
    /// <returns>Where the files are that couldn't be moved back</returns>
    private static List<string> Rollback(List<(string From, string To)> moves)
    {
        var failed = new List<string>();
        for (var i = moves.Count - 1; i >= 0; i--)
        {
            var (from, to) = moves[i];
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                File.Move(to, from, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add(to);
            }
        }
        return failed;
    }

    /// <summary>
    /// The archive's files and where they go in the Anomaly folder. Most engines are laid out like
    /// the Anomaly folder, with their exes in a bin folder. Some, e.g. quark-engine, have their exes
    /// at the root beside the folders that go in the Anomaly folder, e.g. gamedata, so the files at
    /// the root go in bin. Either can be in a folder of its own.
    /// </summary>
    /// <returns>Each file's path in <paramref name="extracted"/> and where it goes in the Anomaly folder with / separators, or null when it has no bin folder or exe</returns>
    internal static List<(string Source, string Target)>? GetEngineFiles(string extracted)
    {
        var root =
            IsEngine(extracted) ? extracted
            : Directory.GetFiles(extracted).Length == 0
            && Directory.GetDirectories(extracted) is [var only]
            && IsEngine(only)
                ? only
            : null;
        if (root is null)
        {
            return null;
        }

        var exesAtRoot = !HasBin(root);
        return Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(source =>
            {
                var relative = Path.GetRelativePath(root, source)
                    .Replace(Path.DirectorySeparatorChar, '/');
                return (
                    Source: source,
                    Target: exesAtRoot && !relative.Contains('/') ? $"bin/{relative}" : relative
                );
            })
            .OrderBy(x => x.Target, StringComparer.OrdinalIgnoreCase)
            .ToList();

        static bool IsEngine(string dir) =>
            HasBin(dir)
            || Directory
                .EnumerateFiles(dir)
                .Any(x =>
                    string.Equals(Path.GetExtension(x), ".exe", StringComparison.OrdinalIgnoreCase)
                );

        static bool HasBin(string dir) =>
            Directory
                .EnumerateDirectories(dir)
                .Any(x =>
                    string.Equals(Path.GetFileName(x), "bin", StringComparison.OrdinalIgnoreCase)
                );
    }

    private static void DeleteDirectory(string dir)
    {
        if (Directory.Exists(dir))
        {
            DirUtils.NormalizePermissions(dir);
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Deletes the folder if it has no files, in it or its subfolders
    /// </summary>
    private static void DeleteEmptyDirectories(string dir)
    {
        try
        {
            if (
                Directory.Exists(dir)
                && !Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()
            )
            {
                Directory.Delete(dir, true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void OnProgress(
        AnomalyEngineRelease release,
        GammaProgressType type,
        double? pct,
        string archivePath,
        DownloadProgress? download = null
    ) =>
        gammaProgress.OnProgressChanged(
            new GammaProgress.GammaInstallProgressEventArgs
            {
                Name = release.Engine.Name,
                ProgressType = type,
                Progress = pct,
                BytesDownloaded = download?.BytesRead,
                TotalBytes = download?.TotalBytes,
                Url = release.Url,
                ArchiveName = release.AssetName,
                DownloadPath = archivePath,
                ExtractPath = archivePath,
            }
        );
}

public class AnomalyEngineException(string message, Exception? innerException = null)
    : Exception(message, innerException);
