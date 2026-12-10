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
    ProgressLoggingService progressLoggingService
)
{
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
