using Stalker.Gamma.GammaInstallerServices;

namespace Stalker.Gamma.Tests;

/// <summary>
/// The [complete/total] count shown with progress includes each record as it completes
/// </summary>
public class GammaProgressTests
{
    private readonly GammaProgress _progress = new() { TotalMods = 2 };
    private readonly List<GammaProgress.GammaInstallProgressEventArgs> _raised = [];

    public GammaProgressTests() => _progress.ProgressChanged += (_, e) => _raised.Add(e);

    private static GammaProgress.GammaInstallProgressEventArgs Event(string name, double pct) =>
        new()
        {
            Name = name,
            ProgressType = GammaProgressType.Extract,
            Progress = pct,
            Url = "",
            ArchiveName = "",
            DownloadPath = "",
            ExtractPath = "",
        };

    [Fact]
    public void Completing_a_record_raises_its_last_event_again_with_the_new_count()
    {
        _progress.OnProgressChanged(Event("a", 1));
        _progress.OnProgressChanged(Event("b", 0.5));

        _progress.IncrementCompletedMods("a");

        var last = _raised[^1];
        Assert.Equal(("a", 1d, 1, 2), (last.Name, last.Progress!.Value, last.Complete, last.Total));
        // the event it was copied from keeps the count it was raised with
        Assert.Equal(0, _raised[0].Complete);
        Assert.NotSame(_raised[0], last);
    }

    [Fact]
    public void Record_that_raised_nothing_raises_the_latest_event_again()
    {
        _progress.OnProgressChanged(Event("a", 1));
        _progress.IncrementCompletedMods("a");

        // e.g. skipped because a resumed install already completed it
        _progress.IncrementCompletedMods("skipped");

        Assert.Equal(("a", 2, 2), (_raised[^1].Name, _raised[^1].Complete, _raised[^1].Total));
    }

    [Fact]
    public void Nothing_is_raised_before_any_progress()
    {
        _progress.IncrementCompletedMods("a");

        Assert.Empty(_raised);
    }
}
