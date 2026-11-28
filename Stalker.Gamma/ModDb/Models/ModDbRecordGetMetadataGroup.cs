using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Models;

namespace Stalker.Gamma.ModDb.Models;

public class ModDbRecordGetMetadataGroup(
    GammaProgress gammaProgress,
    IList<ModDbRecordGetMetadata> modDbRecords
) : IDownloadableRecord
{
    public string Name => _modDbRecords.First().Name;
    public string ArchiveName => _modDbRecords.First().ArchiveName;
    public string DownloadPath => _modDbRecords.First().DownloadPath;
    private string StartLink => _modDbRecords.First().StartLink;

    // the archive name isn't known until the metadata is retrieved during download
    public string ResumeKey => $"{Name} | {StartLink}";
    private string Md5 => _modDbRecords.First().Md5;

    public virtual async Task DownloadAsync(CancellationToken cancellationToken) =>
        await _modDbRecords.First().DownloadAsync(cancellationToken);

    public virtual async Task ExtractAsync(CancellationToken cancellationToken)
    {
        foreach (var modDbRecord in _modDbRecords)
        {
            modDbRecord.ArchiveName = ArchiveName;
            modDbRecord.Md5 = Md5;
            modDbRecord.StartLink = StartLink;

            await modDbRecord.ExtractAsync(cancellationToken);
        }
        _gammaProgress.IncrementCompletedMods(Name);
    }

    public bool Downloaded => _modDbRecords.Any(x => x.Downloaded);

    public bool ArchiveExists() => _modDbRecords.First().ArchiveExists();

    public void DeleteArchive() => _modDbRecords.First().DeleteArchive();

    private readonly GammaProgress _gammaProgress = gammaProgress;
    private readonly IList<ModDbRecordGetMetadata> _modDbRecords = modDbRecords;
}
