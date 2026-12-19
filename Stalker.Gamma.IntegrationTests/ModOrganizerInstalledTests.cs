using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Models;
using Stalker.Gamma.ModOrganizer.DownloadModOrganizer;
using Stalker.Gamma.Services;

namespace Stalker.Gamma.IntegrationTests;

/// <summary>
/// Mod Organizer only counts as installed once all of it was extracted
/// </summary>
public class ModOrganizerInstalledTests : IDisposable
{
    private const string Version = "v2.5.2";

    private readonly FakeGamma _fake = new();
    private readonly DownloadModOrganizerService _service = new(
        null!, // nothing is downloaded
        new ArchiveService(),
        new GammaProgress(),
        new StalkerGammaSettings()
    );

    private string Mo2Exe => Path.Join(_fake.Gamma, "ModOrganizer.exe");

    public void Dispose() => _fake.Dispose();

    [SevenZipFact]
    public async Task Extracted_version_is_installed()
    {
        Assert.False(_service.IsInstalled(Version, _fake.Gamma));

        await ExtractAsync();

        Assert.True(_service.IsInstalled(Version, _fake.Gamma));
        Assert.False(_service.IsInstalled("v2.5.3", _fake.Gamma));
    }

    [SevenZipFact]
    public async Task Missing_exe_isnt_installed()
    {
        await ExtractAsync();

        File.Delete(Mo2Exe);

        Assert.False(_service.IsInstalled(Version, _fake.Gamma));
    }

    [SevenZipFact]
    public void Install_from_before_the_version_was_recorded_isnt_installed()
    {
        Directory.CreateDirectory(_fake.Gamma);
        File.WriteAllText(Mo2Exe, "mo2");

        Assert.False(_service.IsInstalled(Version, _fake.Gamma));
    }

    [SevenZipFact]
    public async Task Failed_extraction_isnt_installed()
    {
        await ExtractAsync();
        File.WriteAllText(_fake.CachePath($"ModOrganizer.{Version}.7z"), "not an archive");

        await Assert.ThrowsAnyAsync<Exception>(ExtractAsync);

        // even if the exe is there, e.g. from an extraction that stopped halfway
        File.WriteAllText(Mo2Exe, "mo2");
        Assert.False(_service.IsInstalled(Version, _fake.Gamma));
    }

    [SevenZipTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Record_only_skips_an_installed_version_when_asked_to(bool skipIfInstalled)
    {
        await ExtractAsync();
        File.WriteAllText(Mo2Exe, "changed");
        var record = new ModOrganizerRecord(
            _service,
            new GammaProgress(),
            Version,
            _fake.Cache,
            _fake.Gamma,
            skipIfInstalled
        );

        await record.ExtractAsync(CancellationToken.None);

        // full-install doesn't skip it, so it repairs a broken one
        Assert.Equal(skipIfInstalled ? "changed" : "mo2", File.ReadAllText(Mo2Exe));
    }

    private Task ExtractAsync()
    {
        NativeSevenZip.EnsureLoaded();
        return _service.ExtractAsync(Version, _fake.Cache, _fake.Gamma);
    }
}
