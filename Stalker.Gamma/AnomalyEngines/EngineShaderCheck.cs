using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Stalker.Gamma.AnomalyEngines;

/// <summary>
/// Where the game gets a shader file from instead of the engine's archive: a mod, Mod Organizer's
/// overwrite folder, or the Anomaly folder's own gamedata
/// </summary>
/// <param name="Name">What it's called in messages, e.g. the mod's name</param>
/// <param name="Dir">The folder with its gamedata folder in it</param>
public sealed record ShaderProvider(string Name, string Dir);

/// <summary>
/// A header the engine has that a mod replaces with one whose struct lacks fields the engine's
/// has. The engine's shaders that use them don't compile, which the game reports as shader
/// compilation failed.
/// </summary>
/// <param name="Header">The header's path inside gamedata, with / separators, e.g. shaders/r3/common_iostructs.h</param>
/// <param name="Provider">Who replaces it</param>
/// <param name="Struct">The struct, e.g. v_detail</param>
/// <param name="MissingFields">The engine's fields the replacement's struct doesn't have</param>
public sealed record ShaderStructConflict(
    string Header,
    string Provider,
    string Struct,
    IReadOnlyList<string> MissingFields
);

/// <summary>
/// Checks whether the shader headers mods replace still declare what the engine's shaders use.
/// An engine release whose shaders read a new vertex field, e.g. Modded Exes' instanced grass,
/// doesn't work with a mod built for an older one, e.g. Screen Space Shaders, until it's updated.
/// The engine's headers are read from its GitHub repo at the release's tag.
/// </summary>
public partial class EngineShaderCheck(IHttpClientFactory hcf)
{
    private static readonly string[] HeaderExtensions = [".h", ".hlsli"];

    /// <param name="providers">Who replaces the engine's files, highest priority first, as Mod Organizer orders them</param>
    /// <exception cref="HttpRequestException">GitHub couldn't be asked</exception>
    public async Task<List<ShaderStructConflict>> CheckAsync(
        AnomalyEngineRelease release,
        IReadOnlyList<ShaderProvider> providers,
        CancellationToken cancellationToken = default
    )
    {
        var hc = hcf.CreateClient("dlAddon");
        var conflicts = new List<ShaderStructConflict>();
        foreach (var header in await GetEngineHeadersAsync(hc, release, cancellationToken))
        {
            // the path inside the repo's gamedata folder
            var relative = header["gamedata/".Length..];
            var provider = providers
                .Select(x => (x.Name, Path: Path.Join(x.Dir, "gamedata", relative)))
                .FirstOrDefault(x => File.Exists(x.Path));
            if (provider.Path is null)
            {
                continue;
            }

            var engineStructs = ParseStructs(
                await hc.GetStringAsync(
                    $"https://raw.githubusercontent.com/{release.Engine.Repo}/{Uri.EscapeDataString(release.Tag)}/{header}",
                    cancellationToken
                )
            );
            var replacementStructs = ParseStructs(
                await File.ReadAllTextAsync(provider.Path, cancellationToken)
            );
            foreach (var (name, fields) in engineStructs)
            {
                if (
                    replacementStructs.TryGetValue(name, out var replacement)
                    && fields.Except(replacement).ToList() is { Count: > 0 } missing
                )
                {
                    conflicts.Add(new ShaderStructConflict(relative, provider.Name, name, missing));
                }
            }
        }
        return conflicts;
    }

    /// <summary>
    /// The paths of the engine's shader headers in its repo, e.g. gamedata/shaders/r3/common_iostructs.h
    /// </summary>
    private static async Task<List<string>> GetEngineHeadersAsync(
        HttpClient hc,
        AnomalyEngineRelease release,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://api.github.com/repos/{release.Engine.Repo}/git/trees/{Uri.EscapeDataString(release.Tag)}?recursive=1"
        );
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await hc.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var tree = await JsonSerializer.DeserializeAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            GitHubTreeCtx.Default.GitHubTree,
            cancellationToken
        );
        return (tree?.Tree ?? [])
            .Where(x =>
                x is { Type: "blob", Path: not null }
                && x.Path.StartsWith("gamedata/shaders/", StringComparison.OrdinalIgnoreCase)
                && HeaderExtensions.Contains(
                    Path.GetExtension(x.Path),
                    StringComparer.OrdinalIgnoreCase
                )
            )
            .Select(x => x.Path!)
            .ToList();
    }

    /// <summary>
    /// The structs HLSL source declares and the names of their fields. Every field is counted,
    /// whichever branch of an #ifdef it's in, since a replacement has to declare all of them for
    /// the engine's shaders to compile on every renderer.
    /// </summary>
    public static Dictionary<string, List<string>> ParseStructs(string source)
    {
        source = Comments().Replace(source, "");
        source = Preprocessor().Replace(source, "");
        var structs = new Dictionary<string, List<string>>();
        foreach (Match match in Struct().Matches(source))
        {
            var fields = new List<string>();
            foreach (var declaration in match.Groups[2].Value.Split(';'))
            {
                // e.g. "float2 tc : TEXCOORD0" or "float4 m[4]"
                var withoutSemantic = Semantic().Replace(declaration.Trim(), "");
                var identifiers = Identifier()
                    .Matches(ArraySize().Replace(withoutSemantic, ""))
                    .Select(x => x.Value)
                    .ToList();
                if (identifiers.Count >= 2 && !fields.Contains(identifiers[^1]))
                {
                    fields.Add(identifiers[^1]);
                }
            }
            structs[match.Groups[1].Value] = fields;
        }
        return structs;
    }

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"^[ \t]*#[^\n]*", RegexOptions.Multiline)]
    private static partial Regex Preprocessor();

    [GeneratedRegex(@"\bstruct\s+(\w+)\s*\{(.*?)\}\s*;", RegexOptions.Singleline)]
    private static partial Regex Struct();

    [GeneratedRegex(@":\s*\w+\s*$")]
    private static partial Regex Semantic();

    [GeneratedRegex(@"\[[^\]]*\]")]
    private static partial Regex ArraySize();

    [GeneratedRegex(@"\b[A-Za-z_]\w*\b")]
    private static partial Regex Identifier();
}

public sealed class GitHubTree
{
    [JsonPropertyName("tree")]
    public List<GitHubTreeEntry>? Tree { get; set; }
}

public sealed class GitHubTreeEntry
{
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }
}

[JsonSerializable(typeof(GitHubTree))]
public partial class GitHubTreeCtx : JsonSerializerContext;
