using System.IO.Enumeration;
using System.Security.Cryptography;
using ConsoleAppFramework;
using Serilog;
using stalker_gamma_cli.Models;
using stalker_gamma_cli.Services;
using stalker_gamma_cli.Utilities;
using Stalker.Gamma.Factories;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Utilities;

namespace stalker_gamma_cli.Commands;

[RegisterCommands("anomaly")]
public class AnomalyInstallCmd(
    ILogger logger,
    CliSettings cliSettings,
    GammaProgress gammaProgress,
    IDownloadableRecordFactory downloadableRecordFactory,
    UtilitiesReady utilitiesReady,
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
        [Hidden] long progressUpdateIntervalMs = 1000
    )
    {
        gammaProgress.TotalMods = 1;
        return await support.RunAsync(
            InstallCommand,
            "Anomaly install failed!",
            json,
            progressReporting: support.ReportProgress(
                gammaProgress,
                verbose,
                json,
                progressUpdateIntervalMs
            ),
            action: async () =>
            {
                var profile = support.Validate(usesDownloadThreads: false);
                support.ApplySettings(profile, useAnomalyMirror: useAnomalyMirror);
                var anomalyInstaller = downloadableRecordFactory.CreateAnomalyRecord(
                    profile.Cache,
                    profile.Anomaly
                );
                await anomalyInstaller.DownloadAsync(cancellationToken);
                await anomalyInstaller.ExtractAsync(cancellationToken);
                logger.Information("Anomaly install complete");
            }
        );
    }

    /// <summary>
    /// Verifies the integrity of Stalker Anomaly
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
            async () =>
            {
                ValidateDependencies.Validate(utilitiesReady);
                var anomaly = ValidateActiveProfile.Validate(cliSettings.ActiveProfile).Anomaly;
                if (!Directory.Exists(anomaly))
                {
                    throw new DirectoryNotFoundException($"Directory {anomaly} doesn't exist");
                }

                var anomalyToolsPath = Path.Join(anomaly, "tools");
                if (!Directory.Exists(anomalyToolsPath))
                {
                    throw new DirectoryNotFoundException(
                        $"Directory {anomalyToolsPath} doesn't exist"
                    );
                }

                var anomalyChecksumsPath = Path.Join(anomalyToolsPath, "checksums.md5");
                if (!File.Exists(anomalyChecksumsPath))
                {
                    throw new FileNotFoundException($"File {anomalyChecksumsPath} doesn't exist");
                }

                var checksums = await GetChecksums(anomaly, anomalyChecksumsPath);
                var actual = await GetActualHashes(cancellationToken, anomaly);
                var longestPath = checksums.MaxBy(x => x.Path.Length).Path.Length + 5;
                var failures = await ValidateChecksums(checksums, actual, longestPath, json);
                return failures > 0 ? $"{failures} file(s) corrupt or missing" : null;
            }
        );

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

    /// <returns>The number of files that are corrupt or missing</returns>
    private async Task<int> ValidateChecksums(
        List<(string Md5, string Path)> checksums,
        Dictionary<string, Task<string>> actual,
        int longestPath,
        bool json
    )
    {
        var failures = 0;
        for (var i = 0; i < checksums.Count; i++)
        {
            var checksum = checksums[i];
            var status =
                !actual.TryGetValue(checksum.Path, out var md5) ? ChecksumStatus.NotFound
                : checksum.Md5 == await md5 ? ChecksumStatus.Ok
                : ChecksumStatus.Corrupt;
            if (status != ChecksumStatus.Ok)
            {
                failures++;
            }

            if (json)
            {
                JsonOutputUtility.WriteChecksum(checksum.Path, status, i + 1, checksums.Count);
            }
            else if (status == ChecksumStatus.Ok)
            {
                logger.Information(InformationalCheck, checksum.Path.PadRight(longestPath), "OK");
            }
            else
            {
                logger.Error(
                    InformationalCheck,
                    checksum.Path.PadRight(longestPath),
                    status == ChecksumStatus.Corrupt ? "CORRUPT" : "NOT FOUND"
                );
            }
        }
        return failures;
    }

    private static async Task<Dictionary<string, Task<string>>> GetActualHashes(
        CancellationToken cancellationToken,
        string anomaly
    )
    {
        var actual = await new FileSystemEnumerable<FileSystemInfo>(
            anomaly,
            transform: (ref entry) => entry.ToFileSystemInfo(),
            new EnumerationOptions { RecurseSubdirectories = true }
        )
            .Where(x => !x.Attributes.HasFlag(FileAttributes.Directory))
            .ToAsyncEnumerable()
            .Select(x => x.FullName)
            .ToDictionaryAsync(
                x => x,
                async x =>
                    await HashUtils.HashFile(
                        x,
                        HashAlgorithmName.MD5,
                        cancellationToken: cancellationToken
                    ),
                cancellationToken: cancellationToken
            );
        return actual;
    }

    private static async Task<List<(string Md5, string Path)>> GetChecksums(
        string anomaly,
        string anomalyChecksumsPath
    ) =>
        (await File.ReadAllTextAsync(anomalyChecksumsPath))
            .Split(
                Environment.NewLine,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
            .Select(line =>
            {
                var split = line.Split(
                    ' ',
                    2,
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                );
                return (
                    split[0],
                    Path.GetFullPath(
                        Path.Join(
                            split[1]
                                .Replace("*", $"{anomaly}{Path.DirectorySeparatorChar}")
                                .Replace('\\', Path.DirectorySeparatorChar)
                        )
                    )
                );
            })
            .ToList();

    private const string InstallCommand = "anomaly install";
    private const string CheckCommand = "anomaly check";
    private const string InformationalCheck = "{File} | {Status}";
}
