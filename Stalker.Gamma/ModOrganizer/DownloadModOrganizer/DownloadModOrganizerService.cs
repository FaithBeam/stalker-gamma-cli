using System.Security.Cryptography;
using System.Text.Json;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Models;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;
using GetReleaseByTagCtx = Stalker.Gamma.ModOrganizer.DownloadModOrganizer.Entities.Github.GetReleaseByTagCtx;

namespace Stalker.Gamma.ModOrganizer.DownloadModOrganizer;

public static class ModOrganizerRelease
{
    /// <summary>
    /// The Mod Organizer 2 release that's installed
    /// </summary>
    public const string Version = "v2.5.2";
}

public interface IDownloadModOrganizerService
{
    Task DownloadAsync(
        string version = ModOrganizerRelease.Version,
        string cachePath = "",
        string? extractPath = null,
        CancellationToken cancellationToken = default
    );

    void DeleteArchive(string cachePath = "");

    /// <summary>
    /// Whether <paramref name="version"/> was completely extracted to <paramref name="extractPath"/>
    /// </summary>
    bool IsInstalled(string version, string extractPath);

    Task ExtractAsync(
        string version = ModOrganizerRelease.Version,
        string cachePath = "",
        string? extractPath = null,
        string dlUrl = "",
        CancellationToken cancellationToken = default
    );
}

public class DownloadModOrganizerService(
    IHttpClientFactory hcf,
    ArchiveService archiveService,
    GammaProgress gammaProgress,
    StalkerGammaSettings settings
) : IDownloadModOrganizerService
{
    public async Task ExtractAsync(
        string version = ModOrganizerRelease.Version,
        string cachePath = "",
        string? extractPath = null,
        string dlUrl = "",
        CancellationToken cancellationToken = default
    )
    {
        extractPath ??= Path.Join(Path.GetDirectoryName(AppContext.BaseDirectory), "..");
        Directory.CreateDirectory(cachePath);
        Directory.CreateDirectory(extractPath);

        var mo2ArchivePath = GetArchivePath(cachePath, version);
        if (!File.Exists(mo2ArchivePath))
        {
            throw new DownloadModOrganizerException($"Archive {mo2ArchivePath} not found");
        }

        // until it's completely extracted again, it isn't installed
        var installedVersionPath = GetInstalledVersionPath(extractPath);
        File.Delete(installedVersionPath);

        foreach (var folder in _foldersToDelete)
        {
            var path = Path.Join(extractPath, folder);
            if (!Directory.Exists(path))
            {
                continue;
            }

            new DirectoryInfo(path)
                .GetDirectories("*", SearchOption.AllDirectories)
                .ToList()
                .ForEach(di =>
                {
                    di.Attributes &= ~FileAttributes.ReadOnly;
                    di.GetFiles("*", SearchOption.TopDirectoryOnly)
                        .ToList()
                        .ForEach(fi => fi.IsReadOnly = false);
                });
            Directory.Delete(path, true);
        }

        foreach (var file in _filesToDelete)
        {
            var path = Path.Join(extractPath, file);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        // extracted beside the install and then moved into it, because extracting fixes the
        // permissions of everything in the folder it extracts to, and the addons are being
        // installed into the same folder at the same time
        var stagingPath = Path.Join(extractPath, StagingFolderName);
        DeleteDirectory(stagingPath);
        try
        {
            await archiveService.ExtractAsync(
                mo2ArchivePath,
                stagingPath,
                pct =>
                    gammaProgress.OnProgressChanged(
                        new GammaProgress.GammaInstallProgressEventArgs
                        {
                            Name = ProgressName,
                            ProgressType = GammaProgressType.Extract,
                            Progress = pct,
                            Url = dlUrl,
                            ArchiveName = Path.GetFileName(mo2ArchivePath),
                            DownloadPath = cachePath,
                            ExtractPath = mo2ArchivePath,
                        }
                    ),
                ct: cancellationToken
            );
            MoveInto(stagingPath, extractPath);
            await File.WriteAllTextAsync(installedVersionPath, version, cancellationToken);
        }
        finally
        {
            DeleteDirectory(stagingPath);
        }
    }

    public bool IsInstalled(string version, string extractPath)
    {
        var installedVersionPath = GetInstalledVersionPath(extractPath);
        return File.Exists(Path.Join(extractPath, "ModOrganizer.exe"))
            && File.Exists(installedVersionPath)
            && File.ReadAllText(installedVersionPath).Trim() == version;
    }

    /// <summary>
    /// The file the version is written to once it's completely extracted. ModOrganizer.ini has a
    /// version too, but it's still there when extracting a newer one fails.
    /// </summary>
    private static string GetInstalledVersionPath(string extractPath) =>
        Path.Join(extractPath, ".ModOrganizer.installed-version");

    internal const string StagingFolderName = ".ModOrganizer.extracting";

    /// <summary>
    /// The name Mod Organizer's progress events have
    /// </summary>
    internal const string ProgressName = "ModOrganizer";

    /// <summary>
    /// Moves the contents of <paramref name="source"/> into <paramref name="destination"/>,
    /// replacing files that exist and merging folders that exist
    /// </summary>
    internal static void MoveInto(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Move(file, Path.Join(destination, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var target = Path.Join(destination, Path.GetFileName(dir));
            if (Directory.Exists(target))
            {
                MoveInto(dir, target);
            }
            else
            {
                Directory.Move(dir, target);
            }
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            DirUtils.NormalizePermissions(path);
            Directory.Delete(path, true);
        }
    }

    /// <summary>
    /// Downloads the release's archive to <paramref name="cachePath"/> unless it's already there.
    /// The releases GAMMA uses have a known url and MD5, so GitHub's API, which is rate limited,
    /// is only asked about other ones.
    /// </summary>
    /// <exception cref="DownloadModOrganizerException">It couldn't be downloaded</exception>
    public async Task DownloadAsync(
        string version = ModOrganizerRelease.Version,
        string cachePath = "",
        string? extractPath = null,
        CancellationToken cancellationToken = default
    )
    {
        extractPath ??= Path.Join(Path.GetDirectoryName(AppContext.BaseDirectory), "..");
        Directory.CreateDirectory(cachePath);
        Directory.CreateDirectory(extractPath);

        var mo2ArchivePath = GetArchivePath(cachePath, version);
        var expectedMd5 = version switch
        {
            "v2.4.4" => settings.ModOrganizer244Md5,
            "v2.5.2" => settings.ModOrganizer252Md5,
            _ => null,
        };
        var url = expectedMd5 is null
            ? $"https://api.github.com/repos/ModOrganizer2/modorganizer/releases/tags/{version}"
            : $"https://github.com/ModOrganizer2/modorganizer/releases/download/{version}/{GetAssetName(version)}";

        try
        {
            if (
                File.Exists(mo2ArchivePath)
                && (
                    expectedMd5 is null
                    || await HashUtils.HashFile(
                        mo2ArchivePath,
                        HashAlgorithmName.MD5,
                        pct => OnProgress(GammaProgressType.CheckMd5, pct),
                        cancellationToken
                    ) == expectedMd5
                )
            )
            {
                return;
            }

            var hc = hcf.CreateClient("dlAddon");
            if (expectedMd5 is null)
            {
                url = await GetDownloadUrlAsync(hc, url, version, cancellationToken);
            }

            await DownloadFileFast.DownloadAsync(
                hc,
                url,
                mo2ArchivePath,
                onProgress: p => OnProgress(GammaProgressType.Download, p.Percent, p),
                cancellationToken,
                expectedMd5: expectedMd5
            );
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DownloadModOrganizerException(
                $"""
                Error downloading Mod Organizer {version}
                Url: {url}
                Exception Message: {e.Message}
                """,
                e
            );
        }

        void OnProgress(GammaProgressType type, double? pct, DownloadProgress? download = null) =>
            gammaProgress.OnProgressChanged(
                new GammaProgress.GammaInstallProgressEventArgs
                {
                    Name = ProgressName,
                    ProgressType = type,
                    Progress = pct,
                    BytesDownloaded = download?.BytesRead,
                    TotalBytes = download?.TotalBytes,
                    Url = url,
                    ArchiveName = Path.GetFileName(mo2ArchivePath),
                    DownloadPath = cachePath,
                    ExtractPath = mo2ArchivePath,
                }
            );
    }

    /// <summary>
    /// Asks GitHub's API for the url of the release's archive
    /// </summary>
    private static async Task<string> GetDownloadUrlAsync(
        HttpClient hc,
        string releaseUrl,
        string version,
        CancellationToken cancellationToken
    )
    {
        using var response = await hc.GetAsync(releaseUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        var release = await JsonSerializer.DeserializeAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            jsonTypeInfo: GetReleaseByTagCtx.Default.GetReleaseByTag,
            cancellationToken
        );
        var assetName = GetAssetName(version);
        var url = release?.Assets?.FirstOrDefault(x => x.Name == assetName)?.BrowserDownloadUrl;
        return string.IsNullOrWhiteSpace(url)
            ? throw new DownloadModOrganizerException($"The release has no {assetName}")
            : url;
    }

    private static string GetAssetName(string version) =>
        $"Mod.Organizer-{(version.StartsWith('v') ? version[1..] : version)}.7z";

    internal static string GetArchivePath(string cachePath, string version) =>
        Path.Join(cachePath, $"ModOrganizer.{version}.7z");

    public void DeleteArchive(string cachePath = "")
    {
        List<string> versions = ["v2.5.2", "v2.4.4"];
        foreach (var version in versions)
        {
            var mo2ArchivePath = GetArchivePath(cachePath, version);
            if (File.Exists(mo2ArchivePath))
            {
                File.Delete(mo2ArchivePath);
            }
        }
    }

    private readonly IReadOnlyList<string> _foldersToDelete =
    [
        "dlls",
        "explorer++",
        "licenses",
        "loot",
        "NCC",
        "platforms",
        "plugins",
        "pythoncore",
        "QtQml",
        "QtQuick.2",
        "resources",
        "styles",
        "stylesheets",
        "translations",
        "tutorials",
    ];

    private readonly IReadOnlyList<string> _filesToDelete =
    [
        "boost_python38-vc142-mt-x64-1_75.dll",
        "dump_running_process.bat",
        "helper.exe",
        "libcrypto-1_1-x64.dll",
        "libffi-7.dll",
        "libssl-1_1-x64.dll",
        "ModOrganizer.exe",
        "nxmhandler.exe",
        "python38.dll",
        "pythoncore.zip",
        "QtWebEngineProcess.exe",
        "uibase.dll",
        "usvfs_proxy_x64.exe",
        "usvfs_proxy_x86.exe",
        "usvfs_x64.dll",
        "usvfs_x86.dll",
    ];
}

public class DownloadModOrganizerException : Exception
{
    public DownloadModOrganizerException(string msg)
        : base(msg) { }

    public DownloadModOrganizerException(string msg, Exception innerException)
        : base(msg, innerException) { }
}
