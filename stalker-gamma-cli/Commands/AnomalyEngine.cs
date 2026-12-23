using System.Globalization;
using System.Text.RegularExpressions;
using ConsoleAppFramework;
using Serilog;
using stalker_gamma_cli.Models;
using stalker_gamma_cli.Services;
using stalker_gamma_cli.Utilities;
using Stalker.Gamma.AnomalyEngines;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Utilities;

namespace stalker_gamma_cli.Commands;

[RegisterCommands("anomaly")]
public partial class AnomalyEngineCmd(
    ILogger logger,
    CliSettings cliSettings,
    GammaProgress gammaProgress,
    AnomalyEngineInstaller engineInstaller,
    AnomalyEngineIdentifier engineIdentifier,
    EngineShaderCheck shaderCheck,
    InstallCommandSupport support
)
{
    /// <summary>
    /// Downloads an engine (the game's exes) from its GitHub releases and extracts it into the Anomaly folder. What it replaces, and for neXt-Ray the gamedata folder, is moved into GAMMA's engine-backups folder, which keeps the newest backup and the original engine's, and the shader cache is deleted. anomaly engine restore puts it back. Which engine and version is installed is recorded in .installed-engine.json in the Anomaly folder. It warns when the engine won't work with the Screen Space Shaders or other shader mods you have enabled. A GAMMA update that changes GAMMA's engine puts it back.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="engine">modded-exes (themrdemonized/xray-monolith, the engine GAMMA comes with), next-ray (Ozicom23/next-ray-engine), or another engine's GitHub repo as owner/name</param>
    /// <param name="tag">The release's tag, e.g. 2026.12.19 or v0.3.0, as anomaly engine versions lists them. Defaults to the latest release.</param>
    /// <param name="asset">The release's file to install, for a release with more than one engine archive. By default the one that isn't debug symbols or a test build is.</param>
    /// <param name="verbose">More verbose logging</param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    /// <param name="progressUpdateIntervalMs">How frequently to write progress to the console in milliseconds</param>
    [Command("engine install")]
    public async Task<int> EngineInstall(
        CancellationToken cancellationToken,
        string engine = "modded-exes",
        string? tag = null,
        string? asset = null,
        bool verbose = false,
        bool json = false,
        [Hidden] long progressUpdateIntervalMs = 1000
    )
    {
        gammaProgress.TotalMods = 1;
        var progressReporting = support.ReportProgress(
            gammaProgress,
            verbose,
            json,
            progressUpdateIntervalMs
        );
        return await support.RunAsync(
            Command,
            "Engine install failed!",
            json,
            progressReporting: progressReporting,
            action: async () =>
            {
                var profile = support.Validate(usesDownloadThreads: false);
                var anomalyEngine = ParseEngine(engine);
                var anomaly = Path.GetFullPath(profile.Anomaly);
                if (!Directory.Exists(Path.Join(anomaly, "bin")))
                {
                    throw new CommandValidationException(
                        $"Anomaly isn't installed in {anomaly}, run anomaly install or full-install first"
                    );
                }

                var release = await engineInstaller.GetReleaseAsync(
                    anomalyEngine,
                    tag,
                    asset,
                    cancellationToken
                );
                logger.Information(
                    "Installing {Engine} {Version} ({Asset})",
                    anomalyEngine.Name,
                    release.Tag,
                    release.AssetName
                );
                var archivePath = await engineInstaller.DownloadAsync(
                    release,
                    Path.GetFullPath(profile.Cache),
                    cancellationToken
                );

                var backupDir = GetBackupDir(profile.Gamma, release);
                AnomalyEngineInstallResult result;
                bool replacesInstalled;
                try
                {
                    replacesInstalled = await AnomalyEngineBackup.IsFromInstallAsync(
                        Path.GetDirectoryName(backupDir)!,
                        anomaly,
                        cancellationToken
                    );
                    result = await engineInstaller.InstallAsync(
                        release,
                        archivePath,
                        anomaly,
                        backupDir,
                        cancellationToken
                    );
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        $"Couldn't install {anomalyEngine.Name}, the files it replaced were put back. Close the game and Mod Organizer and try again: {e.Message}",
                        e
                    );
                }

                // so the messages come after the last progress
                progressReporting.Dispose();
                logger.Information(
                    "Extracted {Count} files into {Anomaly}",
                    result.Files.Count,
                    anomaly
                );
                if (result.BackedUp.Count > 0)
                {
                    logger.Information(
                        "Moved what it replaced into {BackupDir}: {BackedUp}",
                        backupDir,
                        Summarize(result.BackedUp)
                    );
                }
                // even an engine that replaced nothing is recorded, so restoring removes its files
                await AnomalyEngineBackup.WriteManifestAsync(
                    backupDir,
                    new AnomalyEngineManifest(
                        anomalyEngine.Id,
                        release.Tag,
                        release.AssetName,
                        [.. result.Files],
                        [.. result.BackedUp]
                    ),
                    cancellationToken
                );
                await PruneBackupsAsync(backupDir, replacesInstalled, cancellationToken);
                DeleteShaderCache(anomaly);
                await WarnAboutCompatibilityAsync(
                    profile,
                    release,
                    result,
                    anomaly,
                    cancellationToken
                );
                if (json)
                {
                    JsonOutputUtility.WriteEngine(
                        anomalyEngine.Id,
                        release.Tag,
                        release.AssetName,
                        backupDir
                    );
                }
                logger.Information("{Engine} {Version} installed", anomalyEngine.Name, release.Tag);
            }
        );
    }

    /// <summary>
    /// Puts back the engine you had before the last anomaly engine install, or with --original before the first one, from the newest backup in GAMMA's engine-backups folder: the files that install added are deleted, the ones it replaced are copied back and checked, and the shader cache is deleted. The backup is kept, so you can restore it again.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="original">Put back the engine from before any anomaly engine install, e.g. GAMMA's, however many you installed since</param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    [Command("engine restore")]
    public Task<int> EngineRestore(
        CancellationToken cancellationToken,
        bool original = false,
        bool json = false
    ) =>
        support.RunAsync(
            RestoreCommand,
            "Engine restore failed!",
            json,
            async () =>
            {
                var profile = ValidateActiveProfile.Validate(cliSettings.ActiveProfile);
                var anomaly = Path.GetFullPath(profile.Anomaly);
                var backups = Path.Join(Path.GetFullPath(profile.Gamma), "engine-backups");
                var backupDir = AnomalyEngineBackup.FindNewest(backups);
                var originalDir = AnomalyEngineBackup.FindOriginal(backups);
                if (backupDir is null && (originalDir is null || !original))
                {
                    throw new CommandValidationException(
                        originalDir is null
                            ? $"There's no engine backup in {backups} to restore. anomaly engine install makes one"
                            : $"The original engine's is the only backup in {backups}, restore it with --original"
                    );
                }
                if (!Directory.Exists(anomaly))
                {
                    throw new CommandValidationException($"Anomaly directory {anomaly} not found");
                }

                logger.Information(
                    "Restoring {BackupDir}",
                    original ? originalDir ?? backupDir : backupDir
                );
                List<AnomalyEngineRestoreResult> results;
                try
                {
                    results = original
                        ? await AnomalyEngineBackup.RestoreOriginalAsync(
                            backups,
                            anomaly,
                            cancellationToken
                        )
                            ?? throw new CommandValidationException(
                                $"The original engine's backup isn't in {backups}, an older version of anomaly engine install deleted it. Run full-install to get GAMMA's engine back"
                            )
                        :
                        [
                            await AnomalyEngineBackup.RestoreAsync(
                                backupDir!,
                                anomaly,
                                cancellationToken
                            ),
                        ];
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        $"Couldn't restore every file, close the game and Mod Organizer and run anomaly engine restore again. The backup is unchanged: {e.Message}",
                        e
                    );
                }

                // with --original, what one backup put back the next can delete, and the other way round
                var removed = results
                    .SelectMany(x => x.Removed)
                    .Distinct()
                    .Where(x => !File.Exists(Path.Join(anomaly, x)))
                    .ToList();
                var restored = results
                    .SelectMany(x => x.Restored)
                    .Distinct()
                    .Where(x => File.Exists(Path.Join(anomaly, x)))
                    .ToList();
                if (removed.Count > 0)
                {
                    logger.Information(
                        "Deleted {Count} files {Engine} added: {Files}",
                        removed.Count,
                        results is [{ Manifest: { } only }]
                            ? $"{only.Engine} {only.Tag}"
                            : "the installed engines",
                        Summarize(removed)
                    );
                }
                if (results.Any(x => x.Manifest is null))
                {
                    logger.Warning(
                        "This backup is from before installs recorded their files, so files the engine added that weren't there before are left in {Anomaly}",
                        anomaly
                    );
                }
                logger.Information(
                    "Restored {Count} files: {Files}",
                    restored.Count,
                    Summarize(restored)
                );
                DeleteShaderCache(anomaly);
                logger.Information(
                    "Restored the engine from before {Install}",
                    original ? "any was installed"
                        : results[0].Manifest is { } manifest
                            ? $"{manifest.Engine} {manifest.Tag} was installed"
                        : Path.GetFileName(backupDir)
                );
                LogInstalledEngine(await GetInstalledEngineAsync(anomaly, cancellationToken));
            }
        );

    /// <summary>
    /// Lists an engine's releases on GitHub, newest first, with the file anomaly engine install would install from each, and marks the one that's installed in the active profile's Anomaly folder. Pass a release's tag to anomaly engine install --tag to install it.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="engine">modded-exes (themrdemonized/xray-monolith, the engine GAMMA comes with), next-ray (Ozicom23/next-ray-engine), or another engine's GitHub repo as owner/name</param>
    /// <param name="limit">How many releases to list, at most 100</param>
    /// <param name="identify">When it isn't known which engine is installed, e.g. the one GAMMA comes with, compare its exes with the listed releases' and record the one they're from. Only the end of each zip is downloaded, but 7z and rar releases are downloaded whole.</param>
    /// <param name="json">Write output as newline-delimited JSON for GUI wrappers</param>
    [Command("engine versions")]
    public Task<int> EngineVersions(
        CancellationToken cancellationToken,
        string engine = "modded-exes",
        int limit = 10,
        bool identify = false,
        bool json = false
    ) =>
        JsonOutputUtility.RunAsync(
            logger,
            VersionsCommand,
            json,
            async () =>
            {
                var anomalyEngine = ParseEngine(engine);
                if (limit is < 1 or > 100)
                {
                    throw new CommandValidationException(
                        $"--limit must be from 1 to 100, not {limit}"
                    );
                }

                // listing works without a profile, there's just nothing to mark
                var profile = identify
                    ? ValidateActiveProfile.Validate(cliSettings.ActiveProfile)
                    : cliSettings.ActiveProfile;
                var anomaly = profile is null ? null : Path.GetFullPath(profile.Anomaly);
                if (anomaly is not null && !Directory.Exists(Path.Join(anomaly, "bin")))
                {
                    if (identify)
                    {
                        throw new CommandValidationException(
                            $"Anomaly isn't installed in {anomaly}, so there's no engine to identify"
                        );
                    }
                    anomaly = null;
                }

                List<AnomalyEngineVersion> versions;
                try
                {
                    versions = await engineInstaller.ListReleasesAsync(
                        anomalyEngine,
                        limit,
                        cancellationToken
                    );
                }
                catch (AnomalyEngineException e)
                {
                    return JsonOutputUtility.LogError(logger, e.Message);
                }

                var installed = anomaly is null
                    ? null
                    : await GetInstalledEngineAsync(anomaly, cancellationToken);
                if (identify && installed is null)
                {
                    installed = await IdentifyEngineAsync(
                        versions,
                        anomaly!,
                        Path.GetFullPath(profile!.Cache),
                        json,
                        cancellationToken
                    );
                }

                if (json)
                {
                    JsonOutputUtility.WriteEngineVersions(anomalyEngine, versions, installed);
                    return null;
                }
                if (versions.Count == 0)
                {
                    logger.Information("{Engine} has no releases", anomalyEngine.Label);
                    return null;
                }

                logger.Information(
                    "{Engine} releases (https://github.com/{Repo}/releases):",
                    anomalyEngine.Name,
                    anomalyEngine.Repo
                );
                var tagWidth = versions.Max(x => x.Tag.Length);
                foreach (var version in versions)
                {
                    var notes = string.Join(
                        ", ",
                        new[]
                        {
                            installed?.IsRelease(anomalyEngine, version.Tag) != true ? null
                            : installed.Asset == version.Asset ? "installed"
                            // e.g. a test build
                            : $"installed from {installed.Asset}",
                            version.Latest ? "latest, the default without --tag" : null,
                            version.Prerelease ? "pre-release" : null,
                        }.OfType<string>()
                    );
                    // Modded Exes names its releases after their tags, neXt-Ray adds the GAMMA
                    // version they're for
                    var title = GetTitle(anomalyEngine, version);
                    logger.Information(
                        "{Tag} | {Date} | {Asset}{Title}{Notes}",
                        version.Tag.PadRight(tagWidth),
                        version.PublishedAt?.ToString("yyyy-MM-dd") ?? "          ",
                        version.Asset ?? version.AssetError,
                        title is null ? "" : $" | {title}",
                        notes.Length > 0 ? $" ({notes})" : ""
                    );
                }
                if (installed is null)
                {
                    if (identify)
                    {
                        logger.Information(
                            "The installed engine isn't known, its exes aren't all from one of these releases. Check more of them with --limit, or another engine's with --engine"
                        );
                    }
                    else if (anomaly is not null)
                    {
                        logger.Information(
                            "The installed engine isn't known, there's no record of it or its exes were changed since. Add --identify to compare it with these releases"
                        );
                    }
                }
                // another engine's, or older than the ones listed
                else if (!versions.Any(x => installed.IsRelease(anomalyEngine, x.Tag)))
                {
                    LogInstalledEngine(installed);
                }
                return null;
            }
        );

    /// <summary>
    /// The release's title, or null when it only repeats the engine's name and the tag, e.g.
    /// "neXt-Ray 0.2.5" for v0.2.5 or "2026.11.09-prerelease-mt" for 2026.11.09-pre-mt, so
    /// "neXt-Ray 0.3.0 (GAMMA 0.9.5.1)" is shown for the GAMMA version it names
    /// </summary>
    public static string? GetTitle(AnomalyEngine engine, AnomalyEngineVersion version)
    {
        // e.g. quark-engine's 18.12.2026, which the date column already shows
        if (
            string.IsNullOrWhiteSpace(version.Name)
            || DateTime.TryParseExact(
                version.Name.Trim(),
                DateFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out _
            )
        )
        {
            return null;
        }
        var known = Words(engine.Name)
            .Concat(Words(version.Tag))
            .Concat(["pre", "prerelease", "release"])
            .ToHashSet();
        return Words(version.Name).All(known.Contains) ? null : version.Name.Trim();

        // e.g. next, ray, 0.3.0 and gamma for "neXt-Ray 0.3.0 (GAMMA", with a tag's v dropped
        static IEnumerable<string> Words(string value) =>
            TitleWord()
                .Matches(value.ToLowerInvariant())
                .Select(x => x.Value.Trim('.'))
                .Select(x => x.Length > 1 && x[0] == 'v' && char.IsAsciiDigit(x[1]) ? x[1..] : x)
                .Where(x => x.Length > 0);
    }

    private static readonly string[] DateFormats =
    [
        "dd.MM.yyyy",
        "d.M.yyyy",
        "yyyy-MM-dd",
        "yyyy.MM.dd",
        "yyyy.M.d",
        "dd/MM/yyyy",
        "MM/dd/yyyy",
    ];

    [GeneratedRegex("[a-z0-9.]+")]
    private static partial Regex TitleWord();

    /// <summary>
    /// The first few files and how many more there are, e.g. for the 165 files quark-engine adds
    /// </summary>
    public static string Summarize(IReadOnlyCollection<string> files, int max = 10) =>
        files.Count <= max
            ? string.Join(", ", files)
            : $"{string.Join(", ", files.Take(max))} and {files.Count - max} more";

    /// <exception cref="CommandValidationException">It isn't an engine</exception>
    private static AnomalyEngine ParseEngine(string engine) =>
        AnomalyEngine.Parse(engine)
        ?? throw new CommandValidationException(
            $"Unknown engine {engine}. Use {string.Join(", ", AnomalyEngine.Known.Select(x => x.Id))} or a GitHub repo as owner/name"
        );

    /// <summary>
    /// A new folder for each install, in the GAMMA folder since that's outside the Anomaly folder,
    /// where the game would load a backed up gamedata folder, but usually on the same drive
    /// </summary>
    internal static string GetBackupDir(string gamma, AnomalyEngineRelease release) =>
        Path.Join(
            Path.GetFullPath(gamma),
            "engine-backups",
            string.Concat(
                $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{release.Engine.Id}_{release.Tag}".Select(c =>
                    Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c
                )
            )
        );

    /// <summary>
    /// Deletes the backups in <paramref name="backupDir"/>'s folder other than it, so only the
    /// newest is kept. Only folders named like a backup are, so nothing else put there is lost.
    /// </summary>
    /// <returns>The backups that were deleted</returns>
    /// <exception cref="IOException">A backup couldn't be deleted</exception>
    /// <exception cref="UnauthorizedAccessException">A backup couldn't be deleted</exception>
    public static List<string> DeleteOlderBackups(string backupDir)
    {
        var keep = Path.GetFullPath(backupDir);
        var deleted = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(Path.GetDirectoryName(keep)!))
        {
            if (
                string.Equals(Path.GetFullPath(dir), keep, StringComparison.Ordinal)
                || !AnomalyEngineBackup.IsBackupName(Path.GetFileName(dir))
            )
            {
                continue;
            }
            DirUtils.NormalizePermissions(dir);
            Directory.Delete(dir, true);
            deleted.Add(dir);
        }
        return deleted;
    }

    /// <summary>
    /// Keeps the newest backup and the original engine's
    /// </summary>
    /// <param name="replacesInstalled">Whether the engine that was replaced was installed too. If not, it's the original now.</param>
    private async Task PruneBackupsAsync(
        string backupDir,
        bool replacesInstalled,
        CancellationToken cancellationToken
    )
    {
        var backups = Path.GetDirectoryName(backupDir)!;
        try
        {
            if (replacesInstalled)
            {
                await AnomalyEngineBackup.KeepOriginalAsync(backups, backupDir, cancellationToken);
                if (AnomalyEngineBackup.FindOriginal(backups) is { } original)
                {
                    logger.Information(
                        "The engine from before any was installed is kept in {Path}, anomaly engine restore --original puts it back",
                        original
                    );
                }
            }
            else
            {
                AnomalyEngineBackup.StartNewOriginal(backups, backupDir);
            }
            foreach (var dir in DeleteOlderBackups(backupDir))
            {
                logger.Information("Deleted the older engine backup {Path}", dir);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                "Couldn't delete the older engine backups next to {BackupDir}, delete them yourself: {Error}",
                backupDir,
                e.Message
            );
        }
    }

    /// <summary>
    /// Warns when the engine won't work with the mods that are enabled, which the game only
    /// reports once it's started. Checking doesn't fail the install.
    /// </summary>
    private async Task WarnAboutCompatibilityAsync(
        CliProfile profile,
        AnomalyEngineRelease release,
        AnomalyEngineInstallResult result,
        string anomaly,
        CancellationToken cancellationToken
    )
    {
        List<ShaderProvider> providers;
        try
        {
            providers = await GetShaderProvidersAsync(profile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                "Couldn't read your mod list, so whether your mods work with {Engine} {Version} wasn't checked: {Error}",
                release.Engine.Name,
                release.Tag,
                e.Message
            );
            return;
        }

        var warned = WarnAboutScreenSpaceShadersVersion(release, result, anomaly, providers);
        warned |= await WarnAboutShaderConflictsAsync(release, providers, cancellationToken);
        if (warned)
        {
            logger.Warning("Run anomaly engine restore to put back the engine you had before");
        }
    }

    /// <summary>
    /// Warns when the engine's exes support another update of Screen Space Shaders than the one
    /// that's enabled. One built for an older update crashes as soon as its renderer starts.
    /// </summary>
    /// <returns>Whether it warned</returns>
    private bool WarnAboutScreenSpaceShadersVersion(
        AnomalyEngineRelease release,
        AnomalyEngineInstallResult result,
        string anomaly,
        IReadOnlyList<ShaderProvider> providers
    )
    {
        // the highest priority one is the one the game loads
        var sss = providers
            .Select(x => (x.Name, Update: ScreenSpaceShadersVersion.GetModUpdate(x.Name)))
            .FirstOrDefault(x => x.Update is not null);
        if (sss.Update is not { } enabled)
        {
            return false;
        }

        var mismatched = GetSupportedScreenSpaceShaders(result.Files, anomaly)
            .Where(x => x.Supported != enabled)
            .GroupBy(x => x.Supported)
            .ToList();
        foreach (var exes in mismatched)
        {
            logger.Warning(
                "{Engine} {Version} supports Screen Space Shaders {Supported} ({Exes}), but {Mod} is enabled, so the game will likely crash when it starts with \"unhandled exception\". Install a release built for Screen Space Shaders {Enabled} with --tag",
                release.Engine.Name,
                release.Tag,
                exes.Key,
                string.Join(", ", exes.Select(x => x.Exe)),
                sss.Name,
                enabled
            );
        }
        return mismatched.Count > 0;
    }

    /// <summary>
    /// The update of Screen Space Shaders each of the engine's exes supports, for the exes that say
    /// </summary>
    /// <param name="files">The engine's files, by their path inside the Anomaly folder with / separators</param>
    public static List<(string Exe, int Supported)> GetSupportedScreenSpaceShaders(
        IEnumerable<string> files,
        string anomaly
    )
    {
        var supported = new List<(string Exe, int Supported)>();
        foreach (
            var file in files.Where(x =>
                x.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                && x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            try
            {
                if (
                    ScreenSpaceShadersVersion.GetSupportedUpdate(Path.Join(anomaly, file)) is
                    { } update
                )
                {
                    supported.Add((Path.GetFileName(file), update));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return supported;
    }

    /// <summary>
    /// Warns when a mod replaces one of the engine's shader headers with one that's missing what
    /// the engine's shaders use, which the game reports as shader compilation failed
    /// </summary>
    /// <returns>Whether it warned</returns>
    private async Task<bool> WarnAboutShaderConflictsAsync(
        AnomalyEngineRelease release,
        IReadOnlyList<ShaderProvider> providers,
        CancellationToken cancellationToken
    )
    {
        List<ShaderStructConflict> conflicts;
        try
        {
            conflicts = await shaderCheck.CheckAsync(release, providers, cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.Warning(
                "Couldn't check whether your mods' shaders work with {Engine} {Version}: {Error}",
                release.Engine.Name,
                release.Tag,
                e.Message
            );
            return false;
        }

        foreach (var conflict in conflicts)
        {
            logger.Warning(
                "{Provider} replaces the engine's {Header} with one whose {Struct} has no {Fields}, which the shaders of {Engine} {Version} use, so the game will likely fail with \"shader compilation failed\". Install a release made for your GAMMA version with --tag, or wait for an update of {Provider}",
                conflict.Provider,
                conflict.Header,
                conflict.Struct,
                string.Join(", ", conflict.MissingFields),
                release.Engine.Name,
                release.Tag,
                conflict.Provider
            );
        }
        return conflicts.Count > 0;
    }

    /// <summary>
    /// Who replaces the engine's files, highest priority first: Mod Organizer's overwrite folder,
    /// the profile's enabled mods in modlist.txt's order, which lists the highest priority first,
    /// and the Anomaly folder's own gamedata
    /// </summary>
    public static async Task<List<ShaderProvider>> GetShaderProvidersAsync(CliProfile profile)
    {
        var gamma = Path.GetFullPath(profile.Gamma);
        var providers = new List<ShaderProvider>
        {
            new("Mod Organizer's overwrite folder", Path.Join(gamma, "overwrite")),
        };
        var modList = Path.Join(gamma, "profiles", profile.Mo2Profile, "modlist.txt");
        if (File.Exists(modList))
        {
            providers.AddRange(
                (await ModListUtility.GetModListAsync(modList))
                    .Where(x => x.Status == ModStatus.Enabled)
                    .Select(x => new ShaderProvider(x.Name, Path.Join(gamma, "mods", x.Name)))
            );
        }
        providers.Add(
            new ShaderProvider("Anomaly's gamedata folder", Path.GetFullPath(profile.Anomaly))
        );
        return providers;
    }

    /// <summary>
    /// The engine an install recorded, or null when it isn't known. Not being able to check only
    /// warns.
    /// </summary>
    private async Task<InstalledAnomalyEngine?> GetInstalledEngineAsync(
        string anomaly,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await InstalledAnomalyEngine.ReadAsync(anomaly, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.Warning("Couldn't check which engine is installed: {Error}", e.Message);
            return null;
        }
    }

    /// <summary>
    /// Finds which of the releases is installed and records it, so it's only looked for once
    /// </summary>
    private async Task<InstalledAnomalyEngine?> IdentifyEngineAsync(
        IReadOnlyCollection<AnomalyEngineVersion> versions,
        string anomaly,
        string cache,
        bool json,
        CancellationToken cancellationToken
    )
    {
        logger.Information(
            "Comparing the installed engine's exes with {Count} releases",
            versions.Count
        );
        AnomalyEngineIdentifyResult result;
        // for the archives that have to be downloaded whole
        gammaProgress.TotalMods = 1;
        using (support.ReportProgress(gammaProgress, false, json, 1000))
        {
            result = await engineIdentifier.IdentifyAsync(
                versions,
                anomaly,
                cache,
                cancellationToken
            );
        }
        foreach (var (archive, error) in result.Failed)
        {
            logger.Warning(
                "Couldn't check {Version}'s {Asset}: {Error}",
                archive.Tag,
                archive.AssetName,
                error
            );
        }

        if (result.Closest is { } closest)
        {
            logger.Information(
                "The closest is {Version}'s {Asset}: {Same} are from it, but {Different} aren't, so it isn't marked as installed",
                closest.Archive.Tag,
                closest.Archive.AssetName,
                string.Join(", ", closest.Same),
                string.Join(", ", closest.Different)
            );
        }
        if (result.Installed is { } installed)
        {
            try
            {
                await installed.WriteAsync(anomaly, cancellationToken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.Warning("Couldn't record which engine is installed: {Error}", e.Message);
            }
        }
        return result.Installed;
    }

    private void LogInstalledEngine(InstalledAnomalyEngine? installed)
    {
        if (installed is not null)
        {
            logger.Information(
                "The installed engine is {Engine} {Version}",
                installed.Engine,
                installed.Tag
            );
        }
    }

    /// <summary>
    /// Shaders compiled by the old engine break the new one, so Anomaly has to rebuild them
    /// </summary>
    private void DeleteShaderCache(string anomaly)
    {
        try
        {
            if (ShaderCache.Delete(anomaly))
            {
                logger.Information("Deleted shader cache {Path}", ShaderCache.GetPath(anomaly));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                "Couldn't delete the shader cache {Path}, run anomaly purge-shader-cache before starting the game: {Error}",
                ShaderCache.GetPath(anomaly),
                e.Message
            );
        }
    }

    private const string Command = "anomaly engine install";
    private const string VersionsCommand = "anomaly engine versions";
    private const string RestoreCommand = "anomaly engine restore";
}
