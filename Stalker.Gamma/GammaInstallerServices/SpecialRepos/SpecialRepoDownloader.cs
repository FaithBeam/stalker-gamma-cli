using System.Formats.Tar;
using Stalker.Gamma.Models;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.GammaInstallerServices.SpecialRepos;

/// <summary>
/// Gets a special repo's bare git repo into the downloads folder and up to date with its remote
/// </summary>
public class SpecialRepoDownloader(
    IHttpClientFactory hcf,
    GitService gitService,
    GammaProgress gammaProgress,
    StalkerGammaSettings settings
)
{
    private const string GammaReposUrl = "https://github.com/Grokitach";

    private readonly HttpClient _hc = hcf.CreateClient("dlAddon");

    /// <summary>
    /// Fetches the repo at <paramref name="repoPath"/>. When it doesn't exist yet, or the folder
    /// isn't a git repo, it's cloned from <paramref name="url"/>. With
    /// <see cref="StalkerGammaSettings.UseGitRepoMirror"/>, the repo's tar is downloaded and
    /// extracted there instead, unless the url isn't the GAMMA repo the tar was made from, or the
    /// tar can't be downloaded.
    /// </summary>
    /// <param name="name">The repo's name, e.g. Stalker_GAMMA</param>
    /// <param name="repoPath">The bare repo's folder, e.g. downloads/Stalker_GAMMA.git</param>
    /// <param name="url">The repo's url from the profile</param>
    public async Task DownloadAsync(
        string name,
        string repoPath,
        string url,
        Action<GammaProgressType, double> onProgress,
        CancellationToken cancellationToken = default
    )
    {
        if (!GitService.IsValidRepo(repoPath))
        {
            if (Directory.Exists(repoPath))
            {
                gammaProgress.OnWarning(
                    new GammaProgress.GammaInstallWarningEventArgs
                    {
                        Message =
                            $"{name}: {repoPath} isn't a valid git repo, so it's downloaded again",
                    }
                );
            }

            if (
                GetArchiveUrl(
                    name,
                    url,
                    settings.UseGitRepoMirror ? settings.GitRepoMirrorUrl : null
                )
                is not { } archiveUrl
            )
            {
                Clone(repoPath, url, onProgress, cancellationToken);
                return;
            }

            try
            {
                await DownloadArchiveAsync(archiveUrl, repoPath, onProgress, cancellationToken);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                gammaProgress.OnWarning(
                    new GammaProgress.GammaInstallWarningEventArgs
                    {
                        Message =
                            $"{name}: couldn't get {archiveUrl}, cloning {url} instead: {e.Message}",
                        Exception = e,
                    }
                );
                Clone(repoPath, url, onProgress, cancellationToken);
                // the repo exists now, so a partial tar would never be continued. If cloning
                // failed too, it's kept for the next run
                DownloadFileFast.DeletePartial($"{repoPath}.tar");
                return;
            }
        }

        gitService.FetchGitRepo(
            repoPath,
            onProgress: pct => onProgress(GammaProgressType.Download, pct),
            ct: cancellationToken
        );
    }

    /// <summary>
    /// The url of the tar of the GAMMA repo on <paramref name="mirrorUrl"/>, or null when there's
    /// no mirror, or <paramref name="url"/> is another repo, such as a fork or a local folder,
    /// which the tar isn't a copy of
    /// </summary>
    internal static string? GetArchiveUrl(string name, string url, string? mirrorUrl) =>
        !string.IsNullOrWhiteSpace(mirrorUrl)
        && string.Equals(
            NormalizeRepoUrl(url),
            $"{GammaReposUrl}/{name}",
            StringComparison.OrdinalIgnoreCase
        )
            ? $"{mirrorUrl.TrimEnd('/')}/{name}.git.tar"
            : null;

    private static string NormalizeRepoUrl(string url)
    {
        var normalized = url.Trim().TrimEnd('/');
        return normalized.EndsWith(".git", StringComparison.OrdinalIgnoreCase)
            ? normalized[..^4]
            : normalized;
    }

    /// <summary>
    /// Downloads the tar next to <paramref name="repoPath"/> and extracts the repo to it. A run
    /// that's cancelled doesn't start over: a partly downloaded tar is continued if it's unchanged
    /// on the server, and a downloaded tar is kept until it's extracted.
    /// </summary>
    internal async Task DownloadArchiveAsync(
        string archiveUrl,
        string repoPath,
        Action<GammaProgressType, double> onProgress,
        CancellationToken cancellationToken
    )
    {
        var tarPath = $"{repoPath}.tar";
        // the tar is only moved here once it's completely downloaded
        if (!File.Exists(tarPath))
        {
            await DownloadFileFast.DownloadAsync(
                _hc,
                archiveUrl,
                tarPath,
                p => onProgress(GammaProgressType.Download, p.Percent ?? 0),
                cancellationToken,
                // the tars have no MD5, and are too big to start over after Ctrl+C
                resumeIfUnchanged: true
            );
        }

        try
        {
            await ExtractArchiveAsync(tarPath, repoPath, onProgress, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // a corrupt tar would fail the same way every time
            TryDelete(tarPath);
            throw;
        }
        TryDelete(tarPath);
    }

    /// <summary>
    /// Extracts the repo folder in the tar, e.g. Stalker_GAMMA.git, to <paramref name="repoPath"/>.
    /// It's extracted beside it and only moved into place once complete, so an interrupted extract
    /// never leaves a folder that looks like the repo.
    /// </summary>
    internal static async Task ExtractArchiveAsync(
        string tarPath,
        string repoPath,
        Action<GammaProgressType, double> onProgress,
        CancellationToken cancellationToken
    )
    {
        var extractDir = $"{repoPath}.extracting";
        DeleteDirectory(extractDir);
        Directory.CreateDirectory(extractDir);
        try
        {
            await using (
                var tar = new ReadProgressStream(
                    File.OpenRead(tarPath),
                    pct => onProgress(GammaProgressType.Extract, pct)
                )
            )
            {
                await TarFile.ExtractToDirectoryAsync(
                    tar,
                    extractDir,
                    overwriteFiles: true,
                    cancellationToken
                );
            }

            var extractedRepo = Path.Join(extractDir, Path.GetFileName(repoPath));
            if (!Directory.Exists(extractedRepo))
            {
                throw new InvalidDataException(
                    $"{tarPath} doesn't contain the {Path.GetFileName(repoPath)} folder"
                );
            }
            ReplaceRepo(extractedRepo, repoPath);
            onProgress(GammaProgressType.Extract, 1);
        }
        finally
        {
            DeleteDirectory(extractDir);
        }
    }

    /// <summary>
    /// Clones beside <paramref name="repoPath"/> and only moves the repo into place once complete,
    /// so a clone that's killed never leaves a folder that looks like the repo
    /// </summary>
    private void Clone(
        string repoPath,
        string url,
        Action<GammaProgressType, double> onProgress,
        CancellationToken cancellationToken
    )
    {
        var cloneDir = $"{repoPath}.cloning";
        DeleteDirectory(cloneDir);
        try
        {
            gitService.CloneGitRepo(
                cloneDir,
                url,
                onProgress: pct => onProgress(GammaProgressType.Download, pct),
                bare: true,
                ct: cancellationToken
            );
            ReplaceRepo(cloneDir, repoPath);
        }
        finally
        {
            DeleteDirectory(cloneDir);
        }
    }

    /// <summary>
    /// Moves a complete repo to <paramref name="repoPath"/>, replacing a folder that isn't a valid
    /// repo
    /// </summary>
    private static void ReplaceRepo(string newRepo, string repoPath)
    {
        DeleteDirectory(repoPath);
        Directory.Move(newRepo, repoPath);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            // git's pack files are read only
            DirUtils.NormalizePermissions(path);
            Directory.Delete(path, true);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
