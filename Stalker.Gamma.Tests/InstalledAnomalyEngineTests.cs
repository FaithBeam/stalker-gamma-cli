using Stalker.Gamma.AnomalyEngines;

namespace Stalker.Gamma.Tests;

/// <summary>
/// Which of an engine's releases is the installed one
/// </summary>
public class InstalledAnomalyEngineTests
{
    [Theory]
    [InlineData("next-ray", "next-ray", "v0.3.0", true)]
    [InlineData("next-ray", "Ozicom23/next-ray-engine", "v0.3.0", true)]
    [InlineData("Someone/Fork", "someone/fork", "v0.3.0", true)]
    [InlineData("next-ray", "next-ray", "v0.2.0", false)]
    [InlineData("next-ray", "modded-exes", "v0.3.0", false)]
    public void Matches_the_engine_and_tag(
        string installed,
        string engine,
        string tag,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            new InstalledAnomalyEngine(
                installed,
                "v0.3.0",
                "engine.zip",
                DateTimeOffset.UnixEpoch,
                []
            ).IsRelease(AnomalyEngine.Parse(engine)!, tag)
        );
}
