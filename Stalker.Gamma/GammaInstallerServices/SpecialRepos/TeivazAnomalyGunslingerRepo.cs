using Stalker.Gamma.Models;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.GammaInstallerServices.SpecialRepos;

public interface ITeivazAnomalyGunslingerRepo : ISpecialRepo;

public class TeivazAnomalyGunslingerRepo(
    GammaProgress gammaProgress,
    string gammaDir,
    string url,
    string branch,
    SpecialRepoDownloader specialRepoDownloader
) : ITeivazAnomalyGunslingerRepo
{
    public string Name { get; } = "teivaz_anomaly_gunslinger";
    public string ArchiveName { get; } = "";
    protected string Url = url;
    public string Branch { get; } = branch;
    public string DownloadPath => Path.Join(gammaDir, "downloads", $"{Name}.git");
    public string TempDir => Path.Join(gammaDir, "downloads", Name);
    private string GammaModsDir => Path.Join(gammaDir, "mods");
    private readonly GammaProgress _gammaProgress = gammaProgress;

    private const string ModsDirName =
        "312- Gunslinger Guns for Anomaly - Teivazcz & Gunslinger Team";

    private string ExtractPath => Path.Join(GammaModsDir, ModsDirName, "gamedata");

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
                Error downloading from Teivaz Anomaly Gunslinger Repo
                Url: {Url}
                Branch: {Branch}
                Download Path: {DownloadPath}
                Destination Dir: {GammaModsDir}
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
                Error expanding files from Teivaz Anomaly Gunslinger Repo
                Url: {Url}
                Branch: {Branch}
                Download Path: {DownloadPath}
                Destination Dir: {GammaModsDir}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    public string? GetModsDirName(string repoPath) =>
        ISpecialRepo.SplitRepoPath(repoPath).Contains("gamedata") ? ModsDirName : null;

    // every gamedata folder in the repo is merged into the addon's gamedata folder
    public string? GetDestinationPath(string repoPath)
    {
        var segments = ISpecialRepo.SplitRepoPath(repoPath);
        var gamedataIdx = Array.IndexOf(segments, "gamedata");
        return gamedataIdx >= 0 && gamedataIdx < segments.Length - 1
            ? Path.Join([ExtractPath, .. segments[(gamedataIdx + 1)..]])
            : null;
    }

    public virtual Task ExtractAsync(CancellationToken cancellationToken = default)
    {
        var dirs = Directory.GetDirectories(TempDir, "gamedata", SearchOption.AllDirectories);
        var ordered = dirs.Order().ToList();

        try
        {
            foreach (var gameDataDir in ordered)
            {
                DirUtils.CopyDirectory(
                    gameDataDir,
                    ExtractPath,
                    overwrite: true,
                    onProgress: pct => OnProgress(GammaProgressType.Extract, pct),
                    moveFile: true,
                    cancellationToken: cancellationToken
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
            ExtractPath = ExtractPath,
        };
}
