using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Models;

namespace Stalker.Gamma.ModOrganizer.DownloadModOrganizer;

/// <summary>
/// Mod Organizer as a record, so it's retried and reported like an addon when it fails
/// </summary>
public class ModOrganizerRecord(
    IDownloadModOrganizerService downloadModOrganizerService,
    GammaProgress gammaProgress,
    string version,
    string cachePath,
    string extractPath
) : IDownloadableRecord
{
    public string Name => DownloadModOrganizerService.ProgressName;
    public string ArchiveName => Path.GetFileName(DownloadPath);
    public string DownloadPath => DownloadModOrganizerService.GetArchivePath(cachePath, version);
    public bool Downloaded { get; private set; }

    public async Task DownloadAsync(CancellationToken cancellationToken)
    {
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
