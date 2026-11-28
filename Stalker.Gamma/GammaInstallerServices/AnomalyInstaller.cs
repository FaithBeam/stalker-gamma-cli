using System.Security.Cryptography;
using LibSevenZip;
using Stalker.Gamma.Models;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;
using ModDbService = Stalker.Gamma.ModDb.Services.ModDbService;

namespace Stalker.Gamma.GammaInstallerServices;

public interface IAnomalyInstaller : IDownloadableRecord
{
    /// <summary>
    /// The files the last <see cref="IDownloadableRecord.ExtractAsync"/> wrote, by their path
    /// inside the Anomaly folder with / separators
    /// </summary>
    IReadOnlyList<string> ExtractedFiles { get; }
}

public class AnomalyInstaller(
    GammaProgress progress,
    string downloadDirectory,
    string anomalyDir,
    ModDbService modDbService,
    ArchiveService archiveService,
    IHttpClientFactory hcf,
    string? mirrorUrl
) : IAnomalyInstaller
{
    public string Name { get; } = "Stalker Anomaly";
    public string ArchiveName { get; } = "Anomaly-1.5.3-Full.2.7z";
    public string MirrorArchiveName { get; } = "Anomaly-1.5.3-Full.mt-mx5.7z";
    protected string StalkerAnomalyUrl = "https://www.moddb.com/downloads/start/277404";
    private const string NiceUrl =
        "https://www.moddb.com/mods/stalker-anomaly/downloads/stalker-anomaly-153";

    public IGammaProgress Progress => _progress;
    protected string StalkerAnomalyMd5 = "d6bce51a4e6d98f9610ef0aa967ba964";

    // the mirror hosts a repack compressed with multithreaded lzma2 so 7-Zip extracts it on every core
    protected string StalkerAnomalyMirrorMd5 = "123a0566485a77f8d44a659630cce856";
    private readonly GammaProgress _progress = progress;
    private readonly string _downloadDirectory = downloadDirectory;
    private readonly string _anomalyDir = anomalyDir;
    private readonly ModDbService _modDbService = modDbService;
    private readonly ArchiveService _archiveService = archiveService;
    private readonly HttpClient _hc = hcf.CreateClient("dlAddon");
    private readonly string? _mirrorUrl = mirrorUrl;
    private string? _activeUrl;

    // the mirror archive takes priority when it exists because it's only created once its hash matches,
    // and DownloadAsync deletes it if it has since become invalid
    public string DownloadPath =>
        File.Exists(MirrorDownloadPath) ? MirrorDownloadPath : ModDbDownloadPath;
    private string ModDbDownloadPath => Path.Join(_downloadDirectory, ArchiveName);
    private string MirrorDownloadPath => Path.Join(_downloadDirectory, MirrorArchiveName);

    // the mirror downloads here and is only moved to MirrorDownloadPath once its hash matches
    private string MirrorPartialDownloadPath => $"{MirrorDownloadPath}.part";
    private const int MirrorDownloadAttempts = 3;

    /// <summary>
    /// About how big either archive is, which is checked for before downloading it. The mirror's
    /// repack is 9.9 GB.
    /// </summary>
    private const long DownloadBytes = 10_000_000_000;
    private string ExtractPath => _anomalyDir;

    public virtual async Task DownloadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // downloading from the mirror doesn't create it
            Directory.CreateDirectory(_downloadDirectory);
            if (File.Exists(MirrorDownloadPath))
            {
                if (
                    await IsVerifiedAsync(
                        MirrorDownloadPath,
                        StalkerAnomalyMirrorMd5,
                        cancellationToken
                    )
                )
                {
                    return;
                }
                DeleteArchive(MirrorDownloadPath);
            }
            if (File.Exists(ModDbDownloadPath))
            {
                if (await IsVerifiedAsync(ModDbDownloadPath, StalkerAnomalyMd5, cancellationToken))
                {
                    return;
                }
                // otherwise it's left behind when the mirror's archive replaces it
                DeleteArchive(ModDbDownloadPath);
            }

            DiskSpace.Ensure(
                _downloadDirectory,
                DownloadBytes
                    - (
                        File.Exists(MirrorPartialDownloadPath)
                            ? new FileInfo(MirrorPartialDownloadPath).Length
                            : 0
                    ),
                "the Anomaly download"
            );
            if (await TryDownloadFromMirrorAsync(cancellationToken))
            {
                MarkVerified(MirrorDownloadPath, StalkerAnomalyMirrorMd5);
            }
            else
            {
                _activeUrl = null;
                await _modDbService.DownloadAddonAsync(
                    StalkerAnomalyUrl,
                    ModDbDownloadPath,
                    p => OnProgress(GammaProgressType.Download, p.Percent, p),
                    expectedMd5: StalkerAnomalyMd5,
                    cancellationToken: cancellationToken
                );
                MarkVerified(ModDbDownloadPath, StalkerAnomalyMd5);
            }
            Downloaded = true;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnomalyInstallerException(
                $"""
                Error downloading Stalker Anomaly
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    /// <summary>
    /// Downloads the repack from the mirror. Returns false so the caller falls back to ModDB when the mirror
    /// isn't configured, can't be reached, or serves a file that doesn't match its hash.
    /// </summary>
    private async Task<bool> TryDownloadFromMirrorAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_mirrorUrl))
        {
            return false;
        }

        _activeUrl = _mirrorUrl;
        return await TryDownloadFromMirrorAsync(
            _hc,
            _mirrorUrl,
            MirrorPartialDownloadPath,
            MirrorDownloadPath,
            StalkerAnomalyMirrorMd5,
            p => OnProgress(GammaProgressType.Download, p.Percent, p),
            MirrorDownloadAttempts,
            e =>
                _progress.OnWarning(
                    new GammaProgress.GammaInstallWarningEventArgs
                    {
                        Message =
                            $"{Name}: couldn't download {_mirrorUrl}, downloading it from ModDB instead: {e.Message}",
                        Exception = e,
                    }
                ),
            cancellationToken
        );
    }

    /// <summary>
    /// Downloads <paramref name="mirrorUrl"/> to <paramref name="partialPath"/>, checking its MD5 as
    /// it downloads, and moves it to <paramref name="downloadPath"/> once it matches. A dropped
    /// connection is retried, continuing the partial file. Returns false when it still fails or the
    /// MD5 doesn't match, which isn't retried since the mirror would serve the same file again.
    /// </summary>
    /// <param name="onFailure">Gets why it returns false</param>
    internal static async Task<bool> TryDownloadFromMirrorAsync(
        HttpClient hc,
        string mirrorUrl,
        string partialPath,
        string downloadPath,
        string expectedMd5,
        Action<DownloadProgress> onProgress,
        int attempts,
        Action<Exception> onFailure,
        CancellationToken cancellationToken
    )
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await DownloadFileFast.DownloadAsync(
                        hc,
                        mirrorUrl,
                        partialPath,
                        onProgress,
                        cancellationToken,
                        resume: true,
                        expectedMd5: expectedMd5
                    );
                    break;
                }
                // the partial file is kept so the next attempt continues where the connection dropped
                catch (DownloadFileFastException e)
                    when (e is not DownloadFileFastMd5MismatchException
                        && attempt < attempts
                        && !cancellationToken.IsCancellationRequested
                    ) { }
            }

            File.Move(partialPath, downloadPath, overwrite: true);
            return true;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            onFailure(e);
        }

        // a cancelled download skips this and keeps its partial file so the next run resumes it
        if (File.Exists(partialPath))
        {
            File.Delete(partialPath);
        }
        return false;
    }

    /// <summary>
    /// Whether the archive's MD5 matches. Hashing a 10 GB archive takes a while, so once it
    /// matches, its size and modified time are saved beside it, and it isn't hashed again until
    /// they change. 7-Zip still checks each file's CRC when extracting.
    /// </summary>
    private async Task<bool> IsVerifiedAsync(
        string path,
        string md5,
        CancellationToken cancellationToken
    )
    {
        if (
            File.Exists(GetVerifiedPath(path))
            && await File.ReadAllTextAsync(GetVerifiedPath(path), cancellationToken)
                == GetVerifiedStamp(path, md5)
        )
        {
            return true;
        }

        var matches = string.Equals(
            await HashUtils.HashFile(
                path,
                HashAlgorithmName.MD5,
                pct => OnProgress(GammaProgressType.CheckMd5, pct),
                cancellationToken
            ),
            md5,
            StringComparison.OrdinalIgnoreCase
        );
        if (matches)
        {
            MarkVerified(path, md5);
        }
        return matches;
    }

    private static void MarkVerified(string path, string md5)
    {
        try
        {
            File.WriteAllText(GetVerifiedPath(path), GetVerifiedStamp(path, md5));
        }
        // it's only hashed again next time
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string GetVerifiedPath(string path) => $"{path}.verified";

    private static string GetVerifiedStamp(string path, string md5)
    {
        var info = new FileInfo(path);
        return $"{md5.ToLowerInvariant()} {info.Length} {info.LastWriteTimeUtc.Ticks}";
    }

    private static void DeleteArchive(string path)
    {
        File.Delete(path);
        File.Delete(GetVerifiedPath(path));
    }

    public virtual async Task ExtractAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using (var archive = SevenZipArchive.Open(DownloadPath, cancellationToken))
            {
                var files = archive
                    .Entries.Where(x => x is { IsDirectory: false, IsAltStream: false })
                    .ToList();
                // files it overwrites already take up some of the space
                DiskSpace.Ensure(
                    ExtractPath,
                    files.Sum(x =>
                    {
                        var existing = new FileInfo(Path.Join(ExtractPath, x.Path));
                        return Math.Max(
                            0,
                            (long)(x.Size ?? 0) - (existing.Exists ? existing.Length : 0)
                        );
                    }),
                    "extracting Anomaly"
                );
                ExtractedFiles = files.Select(x => x.Path.Replace('\\', '/')).ToList();
            }

            await _archiveService.ExtractAsync(
                DownloadPath,
                ExtractPath,
                pct => OnProgress(GammaProgressType.Extract, pct),
                ct: cancellationToken
            );
            _progress.IncrementCompletedMods(Name);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnomalyInstallerException(
                $"""
                Error extracting Stalker Anomaly
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    public bool Downloaded { get; set; }

    public IReadOnlyList<string> ExtractedFiles { get; private set; } = [];

    private void OnProgress(
        GammaProgressType operation,
        double? pct,
        DownloadProgress? download = null
    ) => _progress.OnProgressChanged(ProgFunc(operation, pct, download));

    private GammaProgress.GammaInstallProgressEventArgs ProgFunc(
        GammaProgressType operation,
        double? pct,
        DownloadProgress? download
    ) =>
        new()
        {
            Name = Name,
            ProgressType = operation,
            Progress = pct,
            BytesDownloaded = download?.BytesRead,
            TotalBytes = download?.TotalBytes,
            Url = _activeUrl ?? StalkerAnomalyUrl,
            ArchiveName = ArchiveName,
            DownloadPath = DownloadPath,
            ExtractPath = ExtractPath,
        };
}

public class AnomalyInstallerException(string message, Exception innerException)
    : Exception(message, innerException);
