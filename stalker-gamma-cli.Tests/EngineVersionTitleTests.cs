using stalker_gamma_cli.Commands;
using Stalker.Gamma.AnomalyEngines;

namespace stalker_gamma_cli.Tests;

/// <summary>
/// anomaly engine versions only shows a release's title when it says more than its tag
/// </summary>
public sealed class EngineVersionTitleTests
{
    [Theory]
    [InlineData(
        "next-ray",
        "v0.3.0",
        "neXt-Ray 0.3.0 (GAMMA 0.9.5.1)",
        "neXt-Ray 0.3.0 (GAMMA 0.9.5.1)"
    )]
    [InlineData("next-ray", "v0.2.5", "neXt-Ray 0.2.5", null)]
    [InlineData("modded-exes", "2026.12.19", "2026.12.19", null)]
    [InlineData("modded-exes", "2026.11.09-pre-mt", "2026.11.09-prerelease-mt", null)]
    [InlineData("modded-exes", "2026.11.09-pre", " ", null)]
    // the date column already shows it
    [InlineData("quark-engine-stalker/quark-engine", "v1.5.5", "18.12.2026", null)]
    [InlineData(
        "modded-exes",
        "2026.12.20",
        "2026.12.20 hotfix for SSS 25",
        "2026.12.20 hotfix for SSS 25"
    )]
    public void Shows_titles_that_say_more_than_the_tag(
        string engine,
        string tag,
        string? title,
        string? expected
    ) =>
        Assert.Equal(
            expected,
            AnomalyEngineCmd.GetTitle(
                AnomalyEngine.Parse(engine)!,
                new AnomalyEngineVersion(tag, title, null, false, false, null, null)
            )
        );
}
