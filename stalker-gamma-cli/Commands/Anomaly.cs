using ConsoleAppFramework;
using Serilog;
using stalker_gamma_cli.Models;
using stalker_gamma_cli.Services;
using stalker_gamma_cli.Utilities;
using Stalker.Gamma.Factories;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.GammaInstallerServices.SpecialRepos;
using Stalker.Gamma.Services;

namespace stalker_gamma_cli.Commands;

[RegisterCommands("anomaly")]
public class AnomalyInstallCmd(
    ILogger logger,
    CliSettings cliSettings,
    GammaProgress gammaProgress,
    IDownloadableRecordFactory downloadableRecordFactory,
    InstallCommandSupport support
)
{
    /// <summary>
    /// Installs Stalker Anomaly.
    /// </summary>
    /// <param name="cancellationToken">
    /// A token to monitor for cancellation requests.
    /// </param>
    /// <param name="verbose">
    /// Indicates whether progress updates should be logged in verbose mode.
    /// </param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    /// <param name="useAnomalyMirror">Download Anomaly from the faith-beam.com mirror first, which extracts faster, and fall back to ModDB if it fails</param>
    /// <param name="cfCookie">Cookie header from a browser that passed ModDB's Cloudflare challenge, e.g. "cf_clearance=...". Requires --user-agent. Defaults to the STALKER_GAMMA_CF_COOKIE environment variable.</param>
    /// <param name="userAgent">User-Agent of the browser --cf-cookie is from, which must be Chrome, Firefox or Safari. Defaults to the STALKER_GAMMA_USER_AGENT environment variable.</param>
    /// <param name="progressUpdateIntervalMs">
    /// The time interval, in milliseconds, at which progress updates are reported.
    /// </param>
    /// <returns>
    /// </returns>
    [Command("install")]
    public async Task<int> AnomalyInstall(
        CancellationToken cancellationToken,
        bool verbose = false,
        bool json = false,
        bool useAnomalyMirror = false,
        string? cfCookie = null,
        string? userAgent = null,
        [Hidden] long progressUpdateIntervalMs = 1000
    )
    {
        gammaProgress.TotalMods = 1;
        return await support.RunAsync(
            InstallCommand,
            "Anomaly install failed!",
            json,
            successMessage: "Anomaly install complete",
            progressReporting: support.ReportProgress(
                gammaProgress,
                verbose,
                json,
                progressUpdateIntervalMs
            ),
            action: async () =>
            {
                var profile = support.Validate(usesDownloadThreads: false);
                support.ApplySettings(
                    profile,
                    useAnomalyMirror: useAnomalyMirror,
                    modDbBrowserSession: BrowserSessionUtility.Resolve(
                        cfCookie,
                        userAgent,
                        stalkerGammaServerUrl: null
                    )
                );
                var anomalyInstaller = downloadableRecordFactory.CreateAnomalyRecord(
                    profile.Cache,
                    profile.Anomaly
                );
                await anomalyInstaller.DownloadAsync(cancellationToken);
                await anomalyInstaller.ExtractAsync(cancellationToken);
                await RestoreGammaFilesAsync(
                    profile,
                    anomalyInstaller.ExtractedFiles,
                    cancellationToken
                );
            }
        );
    }

    /// <summary>
    /// Anomaly's archive has its own versions of files GAMMA replaces, such as its executables, so
    /// reinstalling Anomaly over a GAMMA install would run GAMMA on them. GAMMA's are put back from
    /// the Stalker_GAMMA repo at the installed commit.
    /// </summary>
    private async Task RestoreGammaFilesAsync(
        CliProfile profile,
        IReadOnlyList<string> extractedFiles,
        CancellationToken cancellationToken
    )
    {
        List<string>? restored;
        try
        {
            restored = await StalkerGammaRepo.RestoreAnomalyPatchesAsync(
                profile.Gamma,
                profile.Anomaly,
                profile.StalkerGammaRepoBranch,
                extractedFiles,
                cancellationToken
            );
        }
        catch (Exception e)
            when (e is GitUtilityException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Anomaly was extracted, but GAMMA's files it replaced couldn't be put back. Run 'update apply' or 'full-install' to put them back: {e.Message}",
                e
            );
        }

        if (restored is { Count: > 0 })
        {
            logger.Information(
                "Put back {Count} of GAMMA's files that Anomaly's archive replaced: {Files}",
                restored.Count,
                string.Join(", ", restored)
            );
        }
    }

    /// <summary>
    /// Checks Anomaly's files against the MD5s in its tools/checksums.md5. Only Anomaly's own
    /// files are listed there, not GAMMA's addons or anything in appdata. A file that GAMMA
    /// replaces is reported as changed by GAMMA when it matches the installed Stalker_GAMMA repo,
    /// and fsgame.ltx, which the game edits, as changed by the game.
    /// </summary>
    /// <param name="cancellationToken">
    /// A cancellation token that can be used to abort the operation.
    /// </param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    [Command("check")]
    public Task<int> CheckAnomaly(CancellationToken cancellationToken, bool json = false) =>
        JsonOutputUtility.RunAsync(
            logger,
            CheckCommand,
            json,
            () =>
            {
                ValidateDependencies.ValidateOpenSsl();
                return CheckAnomalyAsync(
                    ValidateActiveProfile.Validate(cliSettings.ActiveProfile),
                    json,
                    cancellationToken
                );
            }
        );

    /// <returns>An error, or null if every file is OK</returns>
    private async Task<string?> CheckAnomalyAsync(
        CliProfile profile,
        bool json,
        CancellationToken cancellationToken
    )
    {
        var anomaly = profile.Anomaly;
        if (!Directory.Exists(anomaly))
        {
            return JsonOutputUtility.LogError(logger, $"Anomaly directory {anomaly} not found");
        }
        var checksumsPath = AnomalyChecksumUtility.GetChecksumsPath(anomaly);
        if (!File.Exists(checksumsPath))
        {
            return JsonOutputUtility.LogError(logger, $"Checksum file {checksumsPath} not found");
        }

        var (checksums, invalidLines) = await AnomalyChecksumUtility.ParseAsync(
            anomaly,
            checksumsPath,
            cancellationToken
        );
        foreach (var line in invalidLines)
        {
            logger.Warning(
                "Skipped line {Line} of {Path}, it isn't a checksum",
                line,
                checksumsPath
            );
        }
        if (checksums.Count == 0)
        {
            return JsonOutputUtility.LogError(logger, $"{checksumsPath} has no checksums");
        }

        var padding = checksums.Max(x => x.RelativePath.Length) + 5;
        var counts = new Dictionary<ChecksumStatus, int>();
        var gammaPatches = GetGammaPatches(profile);
        var results = AnomalyChecksumUtility.Check(checksums, gammaPatches, cancellationToken);
        for (var i = 0; i < results.Count; i++)
        {
            var result = await results[i];
            counts[result.Status] = counts.GetValueOrDefault(result.Status) + 1;
            if (json)
            {
                JsonOutputUtility.WriteChecksum(
                    result.Checksum.FullPath,
                    result.Status,
                    i + 1,
                    results.Count
                );
                if (result.Error is not null)
                {
                    logger.Error(
                        "Couldn't read {File}: {Error}",
                        result.Checksum.FullPath,
                        result.Error
                    );
                }
                continue;
            }

            var file = result.Checksum.RelativePath.PadRight(padding);
            switch (result.Status)
            {
                case ChecksumStatus.Ok:
                    logger.Information(InformationalCheck, file, "OK");
                    break;
                case ChecksumStatus.ChangedByGamma:
                    logger.Information(InformationalCheck, file, "CHANGED BY GAMMA");
                    break;
                case ChecksumStatus.ChangedByGame:
                    logger.Information(InformationalCheck, file, "CHANGED BY GAME");
                    break;
                case ChecksumStatus.Unreadable:
                    logger.Error(InformationalCheck, file, $"UNREADABLE ({result.Error})");
                    break;
                default:
                    logger.Error(
                        InformationalCheck,
                        file,
                        result.Status == ChecksumStatus.Corrupt ? "CORRUPT" : "NOT FOUND"
                    );
                    break;
            }
        }

        // files that don't match Anomaly's but aren't failures
        var changed = string.Join(
            ", ",
            new[]
            {
                (ChecksumStatus.ChangedByGamma, "changed by GAMMA"),
                (ChecksumStatus.ChangedByGame, "changed by the game"),
            }
                .Where(x => counts.GetValueOrDefault(x.Item1) > 0)
                .Select(x => $"{counts[x.Item1]} {x.Item2}")
        );
        var failures =
            results.Count
            - counts.GetValueOrDefault(ChecksumStatus.Ok)
            - counts.GetValueOrDefault(ChecksumStatus.ChangedByGamma)
            - counts.GetValueOrDefault(ChecksumStatus.ChangedByGame);
        if (failures == 0)
        {
            logger.Information(
                changed.Length > 0
                    ? $"All {results.Count} files OK ({changed})"
                    : $"All {results.Count} files OK"
            );
            return null;
        }

        // a repo that couldn't be read was already warned about
        if (
            gammaPatches is null
            && counts.GetValueOrDefault(ChecksumStatus.Corrupt) > 0
            && !Directory.Exists(StalkerGammaRepo.GetRepoPath(profile.Gamma))
        )
        {
            logger.Warning(
                "The {Repo} repo isn't at {Path}, so files GAMMA replaces can't be told apart from corrupt ones",
                StalkerGammaRepo.RepoName,
                StalkerGammaRepo.GetRepoPath(profile.Gamma)
            );
        }

        var breakdown = string.Join(
            ", ",
            new[]
            {
                (ChecksumStatus.Corrupt, "corrupt"),
                (ChecksumStatus.NotFound, "missing"),
                (ChecksumStatus.Unreadable, "unreadable"),
            }
                .Where(x => counts.GetValueOrDefault(x.Item1) > 0)
                .Select(x => $"{counts[x.Item1]} {x.Item2}")
        );
        var error = $"{failures} of {results.Count} file(s) failed: {breakdown}";
        if (changed.Length > 0)
        {
            error += $" ({changed})";
        }
        if (counts.GetValueOrDefault(ChecksumStatus.Unreadable) > 0)
        {
            error += ". Close the game and try again";
        }
        return JsonOutputUtility.LogError(logger, error);
    }

    /// <summary>
    /// The files the installed Stalker_GAMMA repo puts in the Anomaly folder, or null when the repo
    /// isn't there, e.g. after a minimal install, or can't be read
    /// </summary>
    private Dictionary<string, string>? GetGammaPatches(CliProfile profile)
    {
        try
        {
            return StalkerGammaRepo.GetInstalledAnomalyPatches(
                profile.Gamma,
                profile.StalkerGammaRepoBranch
            );
        }
        catch (GitUtilityException e)
        {
            logger.Warning(
                "Couldn't read the {Repo} repo, so files GAMMA replaces can't be told apart from corrupt ones: {Error}",
                StalkerGammaRepo.RepoName,
                e.Message
            );
            return null;
        }
    }

    /// <summary>
    /// Deletes Anomaly's shader cache (appdata/shaders_cache) for the active profile. Anomaly
    /// rebuilds it the next time it starts.
    /// </summary>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    public Task<int> PurgeShaderCache(bool json = false) =>
        JsonOutputUtility.RunAsync(
            logger,
            "anomaly purge-shader-cache",
            json,
            () =>
                Task.FromResult(
                    PurgeShaderCache(ValidateActiveProfile.Validate(cliSettings.ActiveProfile))
                )
        );

    /// <returns>An error, or null if it succeeded</returns>
    private string? PurgeShaderCache(CliProfile profile)
    {
        if (!Directory.Exists(profile.Anomaly))
        {
            return JsonOutputUtility.LogError(
                logger,
                $"Anomaly directory {profile.Anomaly} not found"
            );
        }

        var shaderCache = ShaderCache.GetPath(profile.Anomaly);
        try
        {
            if (!ShaderCache.Delete(profile.Anomaly))
            {
                logger.Information("No shader cache found at {Path}", shaderCache);
                return null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.Error("Couldn't delete {Path}: {ExceptionMessage}", shaderCache, e.Message);
            return JsonOutputUtility.LogError(
                logger,
                "Couldn't delete the shader cache, close the game and try again"
            );
        }

        logger.Information("Deleted shader cache {Path}", shaderCache);
        return null;
    }

    /// <summary>
    /// Deletes ReShade from the Anomaly bin directory: dxgi.dll, d3d9.dll, ReShade's
    /// configs, presets and logs, and the reshade-shaders folder. Other dll wrappers with the same
    /// names, such as DXVK, are deleted too.
    /// </summary>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    public Task<int> DeleteReshade(bool json = false) =>
        JsonOutputUtility.RunAsync(
            logger,
            "anomaly delete-reshade",
            json,
            () =>
                Task.FromResult(
                    DeleteReshade(ValidateActiveProfile.Validate(cliSettings.ActiveProfile))
                )
        );

    /// <returns>An error, or null if it succeeded</returns>
    private string? DeleteReshade(CliProfile profile)
    {
        var anomalyBinDir = Path.Join(profile.Anomaly, "bin");
        if (!Directory.Exists(anomalyBinDir))
        {
            return JsonOutputUtility.LogError(
                logger,
                $"Anomaly bin directory {anomalyBinDir} not found"
            );
        }

        var result = ReshadeFiles.Delete(anomalyBinDir);
        foreach (var path in result.Deleted)
        {
            logger.Information("Deleted {Path}", path);
        }
        foreach (var (path, error) in result.Failed)
        {
            logger.Error("Couldn't delete {Path}: {ExceptionMessage}", path, error.Message);
        }

        if (result.Failed.Count > 0)
        {
            return JsonOutputUtility.LogError(
                logger,
                $"Couldn't delete {result.Failed.Count} ReShade file(s), close the game and Mod Organizer and try again"
            );
        }
        logger.Information(
            result.Deleted.Count == 0 ? "No ReShade files found" : "ReShade files deleted"
        );
        return null;
    }

    private const string InstallCommand = "anomaly install";
    private const string CheckCommand = "anomaly check";
    private const string InformationalCheck = "{File} | {Status}";
}
