using ConsoleAppFramework;
using Serilog;
using stalker_gamma_cli.Models;
using stalker_gamma_cli.Services;
using stalker_gamma_cli.Utilities;
using Stalker.Gamma.Factories;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.GammaInstallerServices.SpecialRepos;
using Stalker.Gamma.Models;
using Stalker.Gamma.ModOrganizer.DownloadModOrganizer;

namespace stalker_gamma_cli.Commands;

[RegisterCommands("cache")]
public class Cache(
    ILogger logger,
    CliSettings cliSettings,
    UtilitiesReady utilitiesReady,
    IGetStalkerModsFromApi getStalkerModsFromApi,
    IModListRecordFactory modListRecordFactory,
    IDownloadableRecordFactory downloadableRecordFactory,
    ProgressLoggingService progressLoggingService,
    InstallCommandSupport support
)
{
    /// <summary>
    /// Create an offline backup: a tar archive of your cache folder and your MO2 profile's modpack_maker_list.txt and modlist.txt, named after the GAMMA version in it. Install it without internet with full-install --offline-archive-path. Needs a full-install that wasn't --minimal, which deletes the cache.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="output">Folder to write the backup to, or the backup's file path. Defaults to the current folder.</param>
    /// <param name="verbose">More verbose logging</param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    /// <param name="progressUpdateIntervalMs">How frequently to write progress to the console in milliseconds</param>
    [Command("backup")]
    public async Task<int> Backup(
        CancellationToken cancellationToken,
        string? output = null,
        bool verbose = false,
        bool json = false,
        [Hidden] long progressUpdateIntervalMs = 1000
    ) =>
        await support.RunAsync(
            "cache backup",
            "Backup failed!",
            json,
            async () =>
            {
                var profile = support.Validate(usesDownloadThreads: false);
                var cache = Path.GetFullPath(profile.Cache);
                var mo2ProfilePath = Path.Join(profile.Gamma, "profiles", profile.Mo2Profile);
                var modPackMakerList = Path.Join(
                    mo2ProfilePath,
                    OfflineArchiveUtility.ModPackMakerListFileName
                );
                var modList = Path.Join(mo2ProfilePath, OfflineArchiveUtility.ModListFileName);
                ValidateBackup(cache, modPackMakerList, modList);

                var gammaVersion = OfflineBackupUtility.GetGammaVersion(
                    cache,
                    profile.StalkerGammaRepoBranch
                );
                if (gammaVersion is null)
                {
                    logger.Warning(
                        "There's no GAMMA version in {PatchNotes} in {Repo}, so the backup isn't named after one",
                        OfflineBackupUtility.PatchNotesFileName,
                        OfflineBackupUtility.GetStalkerGammaRepoPath(cache)
                    );
                }
                var outputPath = OfflineBackupUtility.ResolveOutputPath(
                    output,
                    OfflineBackupUtility.GetFileName(gammaVersion, DateTime.Now)
                );
                if (File.Exists(outputPath) || Directory.Exists(outputPath))
                {
                    throw new CommandValidationException(
                        $"{outputPath} already exists. Delete it or pass another --output"
                    );
                }
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

                logger.Information(
                    "Backing up GAMMA {GammaVersion} from {Cache} to {Backup}",
                    gammaVersion ?? "(unknown version)",
                    cache,
                    outputPath
                );
                var result = await OfflineBackupUtility.CreateAsync(
                    cache,
                    modPackMakerList,
                    modList,
                    outputPath,
                    BackupProgress(outputPath, cache, verbose, json, progressUpdateIntervalMs),
                    cancellationToken
                );
                if (json)
                {
                    JsonOutputUtility.WriteOfflineBackup(result.Path, gammaVersion);
                }
                logger.Information(
                    "Backed up {Files} files ({Gb:F1} GB) to {Backup}",
                    result.Files,
                    result.Bytes / 1e9,
                    result.Path
                );
                logger.Information(
                    "Install it with: stalker-gamma full-install --offline-archive-path \"{Backup}\"",
                    result.Path
                );
            }
        );

    /// <exception cref="CommandValidationException">The cache or lists can't be backed up</exception>
    private static void ValidateBackup(string cache, string modPackMakerList, string modList)
    {
        if (!Directory.Exists(OfflineBackupUtility.GetStalkerGammaRepoPath(cache)))
        {
            throw new CommandValidationException(
                $"{OfflineBackupUtility.GetStalkerGammaRepoPath(cache)} doesn't exist, so {cache} can't be installed offline. Run full-install without --minimal first"
            );
        }
        foreach (var list in new[] { modPackMakerList, modList })
        {
            if (!File.Exists(list))
            {
                throw new CommandValidationException(
                    $"{list} doesn't exist. Run full-install first, or check mo2Profile in your profile with 'config info'"
                );
            }
        }
    }

    private Action<double> BackupProgress(
        string outputPath,
        string cache,
        bool verbose,
        bool json,
        long progressUpdateIntervalMs
    )
    {
        var writeProgress = support.GetProgressWriter(verbose, json);
        var archiveName = Path.GetFileName(outputPath);
        return ProgressThrottleUtility.Throttle<double>(
            pct =>
                writeProgress(
                    new GammaProgress.GammaInstallProgressEventArgs
                    {
                        // the file name is cut off in the progress line, and the path is logged
                        // before and after
                        Name = "Offline backup",
                        ProgressType = GammaProgressType.Archive,
                        Progress = pct,
                        Url = "",
                        ArchiveName = archiveName,
                        DownloadPath = outputPath,
                        ExtractPath = cache,
                        Complete = pct >= 1 ? 1 : 0,
                        Total = 1,
                    }
                ),
            TimeSpan.FromMilliseconds(progressUpdateIntervalMs)
        );
    }

    /// <summary>
    /// Check for out-of-date addons that can be pruned.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    [Command("prune check")]
    public async Task<int> PruneCheck(CancellationToken cancellationToken, bool json = false)
    {
        var pruneCheckLogic = new PruneCheck(
            logger,
            cliSettings,
            utilitiesReady,
            getStalkerModsFromApi,
            modListRecordFactory,
            downloadableRecordFactory,
            progressLoggingService
        );
        return await pruneCheckLogic.ExecuteAsync(json, cancellationToken);
    }

    /// <summary>
    /// Prune out-of-date addons.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    [Command("prune apply")]
    public async Task<int> PruneApply(CancellationToken cancellationToken, bool json = false)
    {
        var pruneApplyLogic = new PruneApply(
            logger,
            cliSettings,
            utilitiesReady,
            getStalkerModsFromApi,
            modListRecordFactory,
            downloadableRecordFactory,
            progressLoggingService
        );
        return await pruneApplyLogic.ExecuteAsync(json, cancellationToken);
    }
}

public abstract class PruneLogic(
    ILogger logger,
    CliSettings cliSettings,
    UtilitiesReady utilitiesReady,
    IGetStalkerModsFromApi getStalkerModsFromApi,
    IModListRecordFactory modListRecordFactory,
    IDownloadableRecordFactory downloadableRecordFactory,
    ProgressLoggingService progressLoggingService
)
{
    protected ILogger Logger { get; } = logger;
    private CliSettings CliSettings { get; set; } = cliSettings;
    private UtilitiesReady UtilitiesReady { get; set; } = utilitiesReady;

    private IGetStalkerModsFromApi GetStalkerModsFromApi { get; set; } = getStalkerModsFromApi;

    private IModListRecordFactory ModListRecordFactory { get; set; } = modListRecordFactory;

    private IDownloadableRecordFactory DownloadableRecordFactory { get; set; } =
        downloadableRecordFactory;

    private ProgressLoggingService ProgressLoggingService { get; set; } = progressLoggingService;

    protected bool Json { get; private set; }

    public async Task<int> ExecuteAsync(bool json, CancellationToken cancellationToken = default)
    {
        Json = json;
        var statusCode = 0;
        string? error = null;

        try
        {
            ValidateDependencies.Validate(UtilitiesReady);
            ValidateActiveProfile.Validate(CliSettings.ActiveProfile);

            var addonArchivesToDelete = await GetAddonsArchivesToDelete(cancellationToken);

            if (addonArchivesToDelete.Count == 0)
            {
                if (Json)
                {
                    JsonOutputUtility.WritePrune(addonArchivesToDelete);
                }
                Logger.Information("No addons to prune");
            }
            else
            {
                var (maxPathLen, maxMbLen) = CalculateMaxLengths(addonArchivesToDelete);

                HandlePrunableArchives(addonArchivesToDelete, maxPathLen, maxMbLen);
            }
        }
        catch (CommandValidationException e)
        {
            statusCode = 1;
            error = JsonOutputUtility.LogError(Logger, e.Message);
        }
        catch (Exception e)
        {
            ProgressLoggingService.WriteToLogFile();
            LoggerExceptionMsg(e);
            statusCode = 1;
            error = e.Message;
        }
        finally
        {
            ProgressLoggingService.WriteToLogFile();
        }

        if (Json)
        {
            JsonOutputUtility.WriteResult(Command, statusCode, error);
        }

        return statusCode;
    }

    protected abstract string Command { get; }

    protected abstract void LoggerExceptionMsg(Exception e);

    protected abstract void HandlePrunableArchives(
        List<FileInfo> addonArchivesToDelete,
        int maxPathLen,
        int maxMbLen
    );

    private static (int maxPathLen, int maxMbLen) CalculateMaxLengths(
        List<FileInfo> addonArchivesToDelete
    )
    {
        var maxPathLen = addonArchivesToDelete.Max(x => x.FullName.Length);
        var maxMbLen = addonArchivesToDelete.Max(x => $"{x.Length / 1024 / 1024}mb".Length);
        return (maxPathLen, maxMbLen);
    }

    protected void LogArchiveDetails(FileInfo archive, int maxPathLen, int maxMbLen)
    {
        // The prune json message lists every archive instead
        if (Json)
        {
            return;
        }
        var mb = archive.Length / 1024 / 1024;
        var date = archive.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
        var paddedArchiveName = archive.FullName.PadRight(maxPathLen);
        var paddedMb = $"{mb}mb".PadRight(maxMbLen);
        Logger.Information(
            TerminalColor.Enabled ? InformationalColor : Informational,
            paddedArchiveName,
            paddedMb,
            date
        );
    }

    protected static long MbToReclaim(List<FileInfo> addonArchivesToDelete)
    {
        var mbToReclaim = addonArchivesToDelete.Sum(x => x.Length) / 1024 / 1024;
        return mbToReclaim;
    }

    private async Task<List<FileInfo>> GetAddonsArchivesToDelete(
        CancellationToken cancellationToken
    )
    {
        var onlineAddonsTxt = await GetStalkerModsFromApi.GetModsAsync(
            CliSettings.ActiveProfile!.ModPackMakerUrl,
            cancellationToken
        );
        var onlineAddons = ModListRecordFactory.Create(onlineAddonsTxt);
        var records = onlineAddons
            .Select(rec =>
                !DownloadableRecordFactory.TryCreate(
                    CliSettings.ActiveProfile.Gamma,
                    rec,
                    out var dlRec
                )
                    ? null
                    : dlRec
            )
            .Where(x => x is not null)
            .Cast<IDownloadableRecord>()
            .ToList();

        // records without a zip name only learn their archive name from ModDB while downloading,
        // so it can't be told whether any archive in the cache is still theirs
        var unknownArchives = records
            .Where(x => string.IsNullOrWhiteSpace(x.ArchiveName))
            .Select(x => x.Name)
            .ToList();
        if (unknownArchives.Count > 0)
        {
            throw new InvalidOperationException(
                $"Unable to prune, the mod pack maker list has no archive name for: {string.Join(", ", unknownArchives)}"
            );
        }

        // compare full paths so a relative gamma folder or different separators still match
        // grouping gives github archives that share a name the names they're downloaded as
        var addonRecords = DownloadableRecordFactory
            .CreateGroupedDownloadableRecords(records)
            .Select(x => Path.GetFullPath(x.DownloadPath))
            .ToHashSet(PathComparer);
        var gammaDownloadsPath = Path.Join(CliSettings.ActiveProfile.Gamma, "downloads");
        var localAddons = new DirectoryInfo(gammaDownloadsPath)
            .GetFiles()
            .Where(local => _ignoreAddons.All(ignore => !local.Name.Contains(ignore)))
            // update apply's record of the commit it installed from each GAMMA repo, not an addon
            .Where(local =>
                !local.Name.EndsWith(
                    UpdateSpecialRepoRecord.AppliedCommitExtension,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .OrderBy(x => x.Name)
            .ToList();
        var addonArchivesToDelete = localAddons
            .Where(x => !addonRecords.Contains(Path.GetFullPath(x.FullName)))
            .ToList();
        return addonArchivesToDelete;
    }

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private const string Informational = "{File} | {Mb} | {Date}";

    private const string InformationalColor =
        "\e[96m{File}\e[0m "
        + "\e[97m|\e[0m "
        + "\e[96m{Mb}\e[0m "
        + "\e[97m|\e[0m "
        + "\e[96m{Date}\e[0m";

    private readonly IReadOnlySet<string> _ignoreAddons = new HashSet<string>
    {
        "Anomaly-1.5.3-Full.2.7z",
        "Anomaly-1.5.3-Full.mt-mx5.7z",
        $"ModOrganizer.{ModOrganizerRelease.Version}.7z",
    };
}

public class PruneCheck(
    ILogger logger,
    CliSettings cliSettings,
    UtilitiesReady utilitiesReady,
    IGetStalkerModsFromApi getStalkerModsFromApi,
    IModListRecordFactory modListRecordFactory,
    IDownloadableRecordFactory downloadableRecordFactory,
    ProgressLoggingService progressLoggingService
)
    : PruneLogic(
        logger,
        cliSettings,
        utilitiesReady,
        getStalkerModsFromApi,
        modListRecordFactory,
        downloadableRecordFactory,
        progressLoggingService
    )
{
    protected override string Command => "cache prune check";

    protected override void LoggerExceptionMsg(Exception e) =>
        Logger.Error(e, "Prune check failed! {ExceptionMessage}", e.Message);

    protected override void HandlePrunableArchives(
        List<FileInfo> addonArchivesToDelete,
        int maxPathLen,
        int maxMbLen
    )
    {
        foreach (var archive in addonArchivesToDelete)
        {
            LogArchiveDetails(archive, maxPathLen, maxMbLen);
        }

        if (Json)
        {
            JsonOutputUtility.WritePrune(addonArchivesToDelete);
        }

        var mbToReclaim = MbToReclaim(addonArchivesToDelete);

        Logger.Information("Total size to reclaim: {Mb} MB", mbToReclaim);

        Logger.Information("Pruning check finished");
    }
}

public class PruneApply(
    ILogger logger,
    CliSettings cliSettings,
    UtilitiesReady utilitiesReady,
    IGetStalkerModsFromApi getStalkerModsFromApi,
    IModListRecordFactory modListRecordFactory,
    IDownloadableRecordFactory downloadableRecordFactory,
    ProgressLoggingService progressLoggingService
)
    : PruneLogic(
        logger,
        cliSettings,
        utilitiesReady,
        getStalkerModsFromApi,
        modListRecordFactory,
        downloadableRecordFactory,
        progressLoggingService
    )
{
    protected override string Command => "cache prune apply";

    protected override void LoggerExceptionMsg(Exception e) =>
        Logger.Error(e, "Prune apply failed! {ExceptionMessage}", e.Message);

    protected override void HandlePrunableArchives(
        List<FileInfo> addonArchivesToDelete,
        int maxPathLen,
        int maxMbLen
    )
    {
        var mbToReclaim = MbToReclaim(addonArchivesToDelete);
        // read before deleting, since a deleted FileInfo can't be read
        var pruned = JsonOutputUtility.ToPruneArchives(addonArchivesToDelete);

        foreach (var archive in addonArchivesToDelete)
        {
            LogArchiveDetails(archive, maxPathLen, maxMbLen);
            archive.Delete();
        }

        if (Json)
        {
            JsonOutputUtility.WritePrune(pruned);
        }

        Logger.Information("Reclaimed {Mb} MB", mbToReclaim);

        Logger.Information("Pruning finished");
    }
}
