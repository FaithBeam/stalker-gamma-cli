using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Models;

namespace Stalker.Gamma.ModOrganizer.DownloadModOrganizer;

/// <summary>
/// Mod Organizer as a record, so it's retried and reported like an addon when it fails
/// </summary>
/// <param name="skipIfInstalled">
/// Don't download or extract it when this version is already installed, which keeps the plugins
/// and stylesheets the user added to its folders
/// </param>
public class ModOrganizerRecord(
    IDownloadModOrganizerService downloadModOrganizerService,
    GammaProgress gammaProgress,
    string version,
    string cachePath,
    string extractPath,
    bool skipIfInstalled
) : IDownloadableRecord
{
    private readonly bool _alreadyInstalled =
        skipIfInstalled && downloadModOrganizerService.IsInstalled(version, extractPath);
    public string Name => DownloadModOrganizerService.ProgressName;
    public string ArchiveName => Path.GetFileName(DownloadPath);
    public string DownloadPath => DownloadModOrganizerService.GetArchivePath(cachePath, version);
    public bool Downloaded { get; private set; }

    public async Task DownloadAsync(CancellationToken cancellationToken)
    {
        if (_alreadyInstalled)
        {
            return;
        }
        await downloadModOrganizerService.DownloadAsync(
            version: version,
            cachePath: cachePath,
            extractPath: extractPath,
            cancellationToken: cancellationToken
        );
        Downloaded = true;
    }

    public async Task ExtractAsync(CancellationToken cancellationToken)
    {
        if (_alreadyInstalled)
        {
            gammaProgress.IncrementCompletedMods(Name);
            gammaProgress.OnProgressChanged(
                new GammaProgress.GammaInstallProgressEventArgs
                {
                    Name = Name,
                    ProgressType = GammaProgressType.Skipped,
                    Progress = 1,
                    Url = "Already installed",
                    ArchiveName = ArchiveName,
                    DownloadPath = DownloadPath,
                    ExtractPath = extractPath,
                }
            );
            return;
        }
        await downloadModOrganizerService.ExtractAsync(
            version: version,
            cachePath: cachePath,
            extractPath: extractPath,
            cancellationToken: cancellationToken
        );
        gammaProgress.IncrementCompletedMods(Name);
    }

    public void DeleteArchive() => downloadModOrganizerService.DeleteArchive(cachePath);
}
