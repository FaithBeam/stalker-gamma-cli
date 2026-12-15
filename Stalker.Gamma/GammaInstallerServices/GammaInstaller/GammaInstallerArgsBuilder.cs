using Stalker.Gamma.Models;

namespace Stalker.Gamma.GammaInstallerServices.GammaInstaller;

public class GammaInstallerArgsBuilder(string anomaly, string gamma, string cache)
{
    private bool _downloadGithubArchives = true;
    private bool _skipExtractOnHashMatch;
    private bool _skipInstalledModOrganizer;
    private IList<IDownloadableRecord> _groupedAddonRecords = [];
    private IDownloadableRecord? _anomalyRecord;
    private CancellationToken _cancellationToken = CancellationToken.None;
    private string _mo2Profile = "G.A.M.M.A";
    private bool _minimal;
    private bool _offline;
    private bool _preserveUserLtx;
    private bool _preserveMcmSettings;
    private string? _modPackMakerPath;
    private string? _modListPath;
    private string? _stalkerGammaServerUrl;
    private ResumeState _resumeState = new();

    public GammaInstallerArgsBuilder WithCancellationToken(CancellationToken ct)
    {
        _cancellationToken = ct;
        return this;
    }

    public GammaInstallerArgsBuilder WithDownloadGithubArchives(bool value = true)
    {
        _downloadGithubArchives = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithSkipExtractOnHashMatch(bool value = true)
    {
        _skipExtractOnHashMatch = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithSkipInstalledModOrganizer(bool value = true)
    {
        _skipInstalledModOrganizer = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithMo2Profile(string profile)
    {
        _mo2Profile = profile;
        return this;
    }

    public GammaInstallerArgsBuilder WithMinimal(bool value = true)
    {
        _minimal = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithOffline(bool value = true)
    {
        _offline = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithPreserveUserLtx(bool value = true)
    {
        _preserveUserLtx = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithPreserveMcmSettings(bool value = true)
    {
        _preserveMcmSettings = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithUseStalkerGammaServerUrl(string? value = null)
    {
        _stalkerGammaServerUrl = value;
        return this;
    }

    public GammaInstallerArgsBuilder WithModPackMakerPath(string? path)
    {
        _modPackMakerPath = path;
        return this;
    }

    public GammaInstallerArgsBuilder WithModListPath(string? path)
    {
        _modListPath = path;
        return this;
    }

    public GammaInstallerArgsBuilder WithGroupedAddonRecords(IList<IDownloadableRecord> records)
    {
        _groupedAddonRecords = records;
        return this;
    }

    public GammaInstallerArgsBuilder WithAnomalyRecord(IDownloadableRecord? record)
    {
        _anomalyRecord = record;
        return this;
    }

    public GammaInstallerArgsBuilder WithResumeState(ResumeState resumeState)
    {
        _resumeState = resumeState;
        return this;
    }

    public GammaInstallerArgs Build() =>
        new()
        {
            Anomaly = anomaly,
            Gamma = gamma,
            Cache = cache,
            DownloadGithubArchives = _downloadGithubArchives,
            SkipExtractOnHashMatch = _skipExtractOnHashMatch,
            SkipInstalledModOrganizer = _skipInstalledModOrganizer,
            CancellationToken = _cancellationToken,
            Mo2Profile = _mo2Profile,
            Minimal = _minimal,
            Offline = _offline,
            PreserveUserLtx = _preserveUserLtx,
            PreserveMcmSettings = _preserveMcmSettings,
            ModPackMakerPath = _modPackMakerPath,
            ModListPath = _modListPath,
            GroupedAddonRecords = _groupedAddonRecords,
            AnomalyRecord = _anomalyRecord,
            StalkerGammaServerUrl = _stalkerGammaServerUrl,
            ResumeState = _resumeState,
        };
}
