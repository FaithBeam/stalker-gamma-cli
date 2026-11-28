using Stalker.Gamma.Models;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.GammaInstallerServices.SpecialRepos;

public interface IStalkerGammaRepo : ISpecialRepo;

public class StalkerGammaRepo(
    GammaProgress gammaProgress,
    string gammaDir,
    string anomalyDir,
    string url,
    string branch,
    SpecialRepoDownloader specialRepoDownloader
) : IStalkerGammaRepo
{
    public const string RepoName = "Stalker_GAMMA";

    /// <summary>
    /// The folder in the repo whose files are moved into the Anomaly folder
    /// </summary>
    public const string AnomalyPatchesFolder = "G.A.M.M.A/modpack_patches";

    /// <summary>
    /// The bare git repo in the downloads folder, which a minimal install deletes
    /// </summary>
    public static string GetRepoPath(string gammaDir) =>
        Path.Join(gammaDir, "downloads", $"{RepoName}.git");

    /// <summary>
    /// The git blob ids of the files the installed commit put in the Anomaly folder, keyed by
    /// their path inside it with / separators, ignoring case
    /// </summary>
    /// <returns>The blob ids, or null when the repo or its installed commit isn't there</returns>
    /// <exception cref="GitUtilityException">The repo couldn't be read</exception>
    public static Dictionary<string, string>? GetInstalledAnomalyPatches(
        string gammaDir,
        string branch
    )
    {
        var repoPath = GetRepoPath(gammaDir);
        return Directory.Exists(repoPath)
            ? GitService.GetBlobIds(
                repoPath,
                UpdateSpecialRepoRecord.GetInstalledCommit(repoPath, branch),
                AnomalyPatchesFolder
            )
            : null;
    }

    /// <summary>
    /// Puts back the installed commit's versions of files in the Anomaly folder that were
    /// overwritten, e.g. by reinstalling Anomaly, which replaces GAMMA's executables with its own.
    /// Only the overwritten files are put back, so GAMMA's files the user changes since, such as
    /// appdata/user.ltx, are left alone.
    /// </summary>
    /// <param name="gammaDir"></param>
    /// <param name="anomalyDir"></param>
    /// <param name="branch"></param>
    /// <param name="overwrittenFiles">The files that were overwritten, by their path inside the Anomaly folder with / separators</param>
    /// <param name="ct"></param>
    /// <returns>The files put back, or null when the repo or its installed commit isn't there</returns>
    /// <exception cref="GitUtilityException">The repo couldn't be read</exception>
    public static async Task<List<string>?> RestoreAnomalyPatchesAsync(
        string gammaDir,
        string anomalyDir,
        string branch,
        IEnumerable<string> overwrittenFiles,
        CancellationToken ct = default
    )
    {
        var repoPath = GetRepoPath(gammaDir);
        if (!Directory.Exists(repoPath))
        {
            return null;
        }
        var commit = UpdateSpecialRepoRecord.GetInstalledCommit(repoPath, branch);
        if (GitService.GetBlobIds(repoPath, commit, AnomalyPatchesFolder) is not { } patches)
        {
            return null;
        }
        var restore = overwrittenFiles
            .Where(patches.ContainsKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (restore.Count == 0)
        {
            return [];
        }

        // on the same drive, so the files are moved instead of copied
        var tempDir = Path.Join(anomalyDir, $".{RepoName}.restoring");
        var prefix = $"{AnomalyPatchesFolder}/";
        try
        {
            DeleteDirectory(tempDir);
            await GitService.ExtractAsync(
                repoPath,
                tempDir,
                // a sha is looked up as is
                branch: commit,
                includePath: path =>
                    ISpecialRepo.NormalizeRepoPath(path) is var normalized
                    && normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && restore.Contains(normalized[prefix.Length..]),
                ct: ct
            );
            DirUtils.CopyDirectory(
                Path.Join(tempDir, AnomalyPatchesFolder),
                anomalyDir,
                moveFile: true,
                cancellationToken: ct
            );
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
        return restore.Order(StringComparer.OrdinalIgnoreCase).ToList();

        static void DeleteDirectory(string dir)
        {
            if (Directory.Exists(dir))
            {
                DirUtils.NormalizePermissions(dir);
                Directory.Delete(dir, true);
            }
        }
    }

    public string Name { get; } = RepoName;
    protected string Url = url;
    public string Branch { get; } = branch;
    public string ArchiveName { get; } = "";
    public string DownloadPath => GetRepoPath(gammaDir);
    public string TempDir => Path.Join(gammaDir, "downloads", Name);
    private string GammaModsDir => Path.Join(gammaDir, "mods");
    private string AnomalyDir => anomalyDir;
    private readonly GammaProgress _gammaProgress = gammaProgress;

    public virtual async Task DownloadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await specialRepoDownloader.DownloadAsync(
                Name,
                DownloadPath,
                Url,
                OnProgress,
                cancellationToken
            );
            Downloaded = true;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SpecialRepoException(
                $"""
                Error downloading from Stalker Gamma Repo
                Url: {Url}
                Branch: {Branch}
                Download Path: {DownloadPath}
                Destination Dir: {GammaModsDir}
                Anomaly Dir: {AnomalyDir}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    public async Task ExpandFilesAsync(
        CancellationToken ct = default,
        Func<string, bool>? includePath = null
    )
    {
        try
        {
            await GitService.ExtractAsync(
                DownloadPath,
                TempDir,
                branch: Branch,
                includePath: includePath,
                ct: ct,
                onProgress: pct => OnProgress(GammaProgressType.Extract, pct)
            );
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            throw new SpecialRepoException(
                $"""
                Error expanding Stalker Gamma Repo
                Url: {Url}
                Branch: {Branch}
                Download Path: {DownloadPath}
                Destination Dir: {GammaModsDir}
                Anomaly Dir: {AnomalyDir}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    public string? GetModsDirName(string repoPath) =>
        ISpecialRepo.SplitRepoPath(repoPath) is { Length: > 3 } segments
        && segments[0] == "G.A.M.M.A"
        && segments[1] == "modpack_addons"
            ? segments[2]
            : null;

    public string? GetDestinationPath(string repoPath) =>
        ISpecialRepo.SplitRepoPath(repoPath) switch
        {
            ["G.A.M.M.A", "modpack_addons", .. var rest] when rest.Length > 0 => Path.Join([
                GammaModsDir,
                .. rest,
            ]),
            ["G.A.M.M.A", "modpack_patches", .. var rest] when rest.Length > 0 => Path.Join([
                AnomalyDir,
                .. rest,
            ]),
            ["G.A.M.M.A_definition_version.txt"] => Path.Join(GammaModsDir, "..", "version.txt"),
            _ => null,
        };

    public virtual Task ExtractAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // these may not exist when only some files were expanded
            var modpackAddonsDir = Path.Join(TempDir, "G.A.M.M.A", "modpack_addons");
            var modpackPatchesDir = Path.Join(TempDir, "G.A.M.M.A", "modpack_patches");
            var definitionVersionPath = Path.Join(TempDir, "G.A.M.M.A_definition_version.txt");
            if (Directory.Exists(modpackAddonsDir))
            {
                DirUtils.CopyDirectory(
                    modpackAddonsDir,
                    GammaModsDir,
                    onProgress: pct => OnProgress(GammaProgressType.Extract, pct),
                    moveFile: true,
                    cancellationToken: cancellationToken
                );
            }
            if (Directory.Exists(modpackPatchesDir))
            {
                DirUtils.CopyDirectory(
                    modpackPatchesDir,
                    AnomalyDir,
                    onProgress: pct => OnProgress(GammaProgressType.Extract, pct),
                    moveFile: true,
                    cancellationToken: cancellationToken
                );
            }
            if (File.Exists(definitionVersionPath))
            {
                File.Copy(
                    definitionVersionPath,
                    Path.Join(GammaModsDir, "..", "version.txt"),
                    true
                );
            }
        }
        finally
        {
            DirUtils.NormalizePermissions(TempDir);
            Directory.Delete(TempDir, true);
        }

        _gammaProgress.IncrementCompletedMods(Name);
        return Task.CompletedTask;
    }

    public bool Downloaded { get; set; }

    private void OnProgress(GammaProgressType operation, double pct) =>
        _gammaProgress.OnProgressChanged(ProgFunc(operation, pct));

    private GammaProgress.GammaInstallProgressEventArgs ProgFunc(
        GammaProgressType operation,
        double pct
    ) =>
        new()
        {
            Name = Name,
            ProgressType = operation,
            Progress = pct,
            Url = Url,
            ArchiveName = ArchiveName,
            DownloadPath = DownloadPath,
            ExtractPath = GammaModsDir,
        };
}
