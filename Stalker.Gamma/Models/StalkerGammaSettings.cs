using LibCurlImpersonate;

namespace Stalker.Gamma.Models;

public class StalkerGammaSettings
{
    public string ModpackMakerList { get; set; } =
        "https://stalker-gamma.com/api/client/v1/mods/list";
    public string? ModListUrl { get; set; }
    public string GammaLargeFilesRepo { get; set; } =
        "https://github.com/Grokitach/gamma_large_files_v2";
    public string GammaLargeFilesRepoBranch { get; set; } = "main";
    public string GammaSetupRepo { get; set; } = "https://github.com/Grokitach/gamma_setup";
    public string GammaSetupRepoBranch { get; set; } = "main";
    public string StalkerGammaRepo { get; set; } = "https://github.com/Grokitach/Stalker_GAMMA";
    public string StalkerGammaRepoBranch { get; set; } = "main";
    public string TeivazAnomalyGunslingerRepo { get; set; } =
        "https://github.com/Grokitach/teivaz_anomaly_gunslinger";
    public string TeivazAnomalyGunslingerRepoBranch { get; set; } = "main";

    public string ModOrganizer244Md5 { get; set; } = "e2bb7233cdab78f56912ebf4a0091768";
    public string ModOrganizer252Md5 { get; set; } = "b223ce1297107adbabb3fbaa3769eb2b";
    public int DownloadThreads { get; set; } = 2;
    public string? StalkerGammaServerUrl { get; set; }

    /// <summary>
    /// The User-Agent and cookies of a browser in which the user passed ModDB's Cloudflare
    /// challenge. ModDB requests are sent as that browser when it's set.
    /// </summary>
    public BrowserSession? ModDbBrowserSession { get; set; }

    /// <summary>
    /// Direct download link to a multithreaded repack of the Anomaly archive.
    /// </summary>
    public string AnomalyMirrorUrl { get; set; } =
        "https://files.faith-beam.com/anomaly/1.5.3/Anomaly-1.5.3-Full.mt-mx5.7z";

    /// <summary>
    /// Download Anomaly from <see cref="AnomalyMirrorUrl"/> first and fall back to ModDB if it fails.
    /// </summary>
    public bool UseAnomalyMirror { get; set; }

    /// <summary>
    /// Where a tar of each GAMMA repo is hosted, as <c>{name}.git.tar</c>. Downloading one and
    /// fetching what's changed since is much faster than cloning the repo from GitHub.
    /// </summary>
    public string GitRepoMirrorUrl { get; set; } = "https://files.faith-beam.com/gitrepos";

    /// <summary>
    /// Get a GAMMA repo that isn't in the downloads folder yet from its tar on
    /// <see cref="GitRepoMirrorUrl"/> first, and clone it from GitHub if that fails.
    /// </summary>
    public bool UseGitRepoMirror { get; set; }
}
