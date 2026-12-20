namespace Stalker.Gamma.AnomalyEngines;

/// <summary>
/// An engine for Anomaly: the game's executables and the engine's own files, released as an
/// archive on GitHub that's extracted into the Anomaly folder. Unlike an addon it replaces files
/// in the Anomaly folder, so Mod Organizer can't install it.
/// </summary>
/// <param name="Id">What it's called on the command line, e.g. next-ray</param>
/// <param name="Name">What it's called in messages</param>
/// <param name="Repo">The GitHub repo its releases are in, as owner/name</param>
/// <param name="MoveAside">
/// Paths in the Anomaly folder, with / separators, that are moved into the backup before it's
/// extracted, because they'd override the engine's files. neXt-Ray's install instructions move
/// the gamedata folder, since GAMMA keeps its engine's scripts and shaders loose in it.
/// </param>
public sealed record AnomalyEngine(
    string Id,
    string Name,
    string Repo,
    IReadOnlyList<string> MoveAside
)
{
    /// <summary>
    /// themrdemonized's Modded Exes, the engine GAMMA comes with
    /// </summary>
    public static readonly AnomalyEngine ModdedExes = new(
        "modded-exes",
        "Modded Exes",
        "themrdemonized/xray-monolith",
        []
    );

    /// <summary>
    /// Ozicom23's neXt-Ray, which is built on Modded Exes
    /// </summary>
    public static readonly AnomalyEngine NextRay = new(
        "next-ray",
        "neXt-Ray",
        "Ozicom23/next-ray-engine",
        ["gamedata"]
    );

    public static IReadOnlyList<AnomalyEngine> Known { get; } = [ModdedExes, NextRay];

    /// <summary>
    /// Its name and repo for messages, e.g. neXt-Ray (Ozicom23/next-ray-engine), or only the repo
    /// for an engine that's known by its repo
    /// </summary>
    public string Label => Name == Repo ? Repo : $"{Name} ({Repo})";

    /// <summary>
    /// A known engine by its id, or any other engine by its GitHub repo, e.g. a fork's
    /// </summary>
    /// <returns>The engine, or null when it's neither</returns>
    public static AnomalyEngine? Parse(string value)
    {
        value = value.Trim();
        if (
            Known.FirstOrDefault(x =>
                string.Equals(x.Id, value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(x.Repo, value, StringComparison.OrdinalIgnoreCase)
            ) is
            { } known
        )
        {
            return known;
        }

        const string gitHub = "https://github.com/";
        var repo = value.StartsWith(gitHub, StringComparison.OrdinalIgnoreCase)
            ? value[gitHub.Length..].TrimEnd('/')
            : value;
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            repo = repo[..^4];
        }
        return
            repo.Split('/') is [var owner, var name]
            && IsRepoNamePart(owner)
            && IsRepoNamePart(name)
            ? new AnomalyEngine(repo, repo, repo, [])
            : null;

        static bool IsRepoNamePart(string part) =>
            part.Length > 0
            && part != "."
            && part != ".."
            && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }
}
