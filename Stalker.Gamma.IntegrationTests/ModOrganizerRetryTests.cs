using Microsoft.Extensions.DependencyInjection;
using Stalker.Gamma.Extensions;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.GammaInstallerServices.GammaInstaller;
using Stalker.Gamma.Models;
using Stalker.Gamma.ModOrganizer.DownloadModOrganizer;

namespace Stalker.Gamma.IntegrationTests;

/// <summary>
/// Runs the online installer with a Mod Organizer download that fails. The list has no addons to
/// download and the repos are cloned from local ones, so nothing touches the network.
/// </summary>
public class ModOrganizerRetryTests : IDisposable
{
    private readonly FakeGamma _fake = new(offlineArchive: true);
    private readonly List<string> _warnings = [];
    private string Mo2Exe => Path.Join(_fake.Gamma, "ModOrganizer.exe");

    public void Dispose() => _fake.Dispose();

    [SevenZipFact]
    public async Task Mod_organizer_is_retried_after_the_addons()
    {
        var downloads = await InstallAsync(failures: 1);

        Assert.Equal(2, downloads);
        Assert.Contains(_warnings, x => x.Contains("ModOrganizer failed, retrying"));
        Assert.Equal("mo2", File.ReadAllText(Mo2Exe));
        // the rest of the install went on
        Assert.True(
            File.Exists(_fake.ModFile("G.A.M.M.A. Core", "gamedata", "configs", "core.ltx"))
        );
    }

    [SevenZipFact]
    public async Task Mod_organizer_failing_again_fails_the_install()
    {
        var e = await Assert.ThrowsAsync<AddonsFailedException>(() => InstallAsync(failures: 2));

        Assert.Equal(["ModOrganizer"], e.AddonNames);
        Assert.Contains("mo2 timed out", e.Message);
        Assert.False(File.Exists(Mo2Exe));
    }

    /// <returns>How many times Mod Organizer's download was started</returns>
    private async Task<int> InstallAsync(int failures)
    {
        NativeSevenZip.EnsureLoaded();
        File.WriteAllText(_fake.ModPackMakerList, " Base");
        var downloads = 0;
        await using var services = new ServiceCollection()
            .RegisterCoreGammaServices()
            .AddScoped<DownloadModOrganizerService>()
            .AddScoped<IDownloadModOrganizerService>(sp => new FakeDownload(
                sp.GetRequiredService<DownloadModOrganizerService>(),
                cachePath =>
                {
                    if (++downloads <= failures)
                    {
                        throw new DownloadModOrganizerException("mo2 timed out");
                    }
                    const string archive = "ModOrganizer.v2.5.2.7z";
                    File.Copy(_fake.CachePath(archive), Path.Join(cachePath, archive));
                }
            ))
            .BuildServiceProvider();
        var settings = services.GetRequiredService<StalkerGammaSettings>();
        settings.StalkerGammaRepo = _fake.RepoPath("Stalker_GAMMA");
        settings.GammaSetupRepo = _fake.RepoPath("gamma_setup");
        settings.GammaLargeFilesRepo = _fake.RepoPath("gamma_large_files_v2");
        settings.TeivazAnomalyGunslingerRepo = _fake.RepoPath("teivaz_anomaly_gunslinger");
        services.GetRequiredService<GammaProgress>().Warning += (_, e) => _warnings.Add(e.Message);
        await using var scope = services.CreateAsyncScope();
        var installer = scope.ServiceProvider.GetRequiredService<IGammaInstaller>();

        // Anomaly isn't installed, but GAMMA changes its user.ltx
        Directory.CreateDirectory(Path.Join(_fake.Anomaly, "appdata"));
        File.WriteAllText(
            Path.Join(_fake.Anomaly, "appdata", "user.ltx"),
            "rs_screenmode fullscreen"
        );

        var args = GammaInstallerArgs
            .Create(_fake.Anomaly, _fake.Gamma, _fake.Cache)
            .WithModPackMakerPath(_fake.ModPackMakerList)
            .WithModListPath(_fake.ModList)
            .Build();
        args.GroupedAddonRecords = await installer.BuildGroupedAddonRecordsAsync(args);
        installer.BuildSpecialRepoRecords(args);
        await installer.InstallAsync(args);
        return downloads;
    }

    private sealed class FakeDownload(IDownloadModOrganizerService inner, Action<string> download)
        : IDownloadModOrganizerService
    {
        public Task DownloadAsync(
            string version,
            string cachePath,
            string? extractPath,
            CancellationToken cancellationToken
        )
        {
            download(cachePath);
            return Task.CompletedTask;
        }

        public bool IsInstalled(string version, string extractPath) =>
            inner.IsInstalled(version, extractPath);

        public void DeleteArchive(string cachePath) => inner.DeleteArchive(cachePath);

        public Task ExtractAsync(
            string version,
            string cachePath,
            string? extractPath,
            string dlUrl,
            CancellationToken cancellationToken
        ) => inner.ExtractAsync(version, cachePath, extractPath, dlUrl, cancellationToken);
    }
}
