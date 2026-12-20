using System.Net;
using Stalker.Gamma.AnomalyEngines;

namespace Stalker.Gamma.Tests;

/// <summary>
/// A mod's shader header that lacks a field the engine's shaders use is reported, like Screen
/// Space Shaders 24's v_detail without the tc Modded Exes 2026.12.19's instanced grass reads
/// </summary>
public class EngineShaderCheckTests : IDisposable
{
    private const string Tree =
        "https://api.github.com/repos/themrdemonized/xray-monolith/git/trees/2026.12.19?recursive=1";
    private const string Raw =
        "https://raw.githubusercontent.com/themrdemonized/xray-monolith/2026.12.19/gamedata/shaders/r3/";

    // as Modded Exes 2026.12.19 declares it
    private const string EngineIoStructs = """
        struct        v_detail
        {
                float4 pos : POSITION; // (float,float,float,1)
        #ifdef USE_DX11
                float2 tc : TEXCOORD0; // texcoord
        #else
                int4 misc : TEXCOORD0;        // (u(Q),v(Q),frac,matrix-id)
        #endif
        };
        struct p_screen
        {
                float4 hpos : SV_Position;
                float2 tc0 : TEXCOORD0;
        };
        """;

    // as Screen Space Shaders 24 declares it
    private const string OldIoStructs = """
        struct        v_detail
        {
                float4      pos                : POSITION;                // (float,float,float,1)
                int4        misc        : TEXCOORD0;        // (u(Q),v(Q),frac,matrix-id)
        };
        /* struct v_unused { float4 x; }; */
        struct p_screen
        {
                float4          hpos 	: SV_Position;
                float2          tc0		: TEXCOORD0;
                float4          extra   : TEXCOORD1;
        };
        """;

    private readonly TempDir _dir = new();
    private readonly List<string> _requests = [];

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Parses_every_field_whichever_ifdef_branch_its_in()
    {
        var structs = EngineShaderCheck.ParseStructs(EngineIoStructs);

        Assert.Equal(["pos", "tc", "misc"], structs["v_detail"]);
        Assert.Equal(["hpos", "tc0"], structs["p_screen"]);
    }

    [Fact]
    public void Ignores_commented_out_structs_and_reads_array_fields()
    {
        var structs = EngineShaderCheck.ParseStructs(
            OldIoStructs + "struct s { float4 m[4]; float3x4 w : TEXCOORD2; };"
        );

        Assert.False(structs.ContainsKey("v_unused"));
        Assert.Equal(["m", "w"], structs["s"]);
    }

    [Fact]
    public async Task Struct_missing_an_engine_field_is_a_conflict()
    {
        _dir.WriteFile("sss/gamedata/shaders/r3/common_iostructs.h", OldIoStructs);

        var conflicts = await CheckAsync(new ShaderProvider("SSS 24", _dir.Join("sss")));

        var conflict = Assert.Single(conflicts);
        Assert.Equal("shaders/r3/common_iostructs.h", conflict.Header);
        Assert.Equal("SSS 24", conflict.Provider);
        Assert.Equal("v_detail", conflict.Struct);
        Assert.Equal(["tc"], conflict.MissingFields);
    }

    [Fact]
    public async Task Only_the_header_the_game_loads_is_checked()
    {
        // the higher priority mod's header is the one the game loads, and it has every field
        _dir.WriteFile("fix/gamedata/shaders/r3/common_iostructs.h", EngineIoStructs);
        _dir.WriteFile("sss/gamedata/shaders/r3/common_iostructs.h", OldIoStructs);

        var conflicts = await CheckAsync(
            new ShaderProvider("Fix", _dir.Join("fix")),
            new ShaderProvider("SSS 24", _dir.Join("sss"))
        );

        Assert.Empty(conflicts);
    }

    [Fact]
    public async Task Headers_nothing_replaces_arent_downloaded()
    {
        var conflicts = await CheckAsync(new ShaderProvider("Empty mod", _dir.Join("empty")));

        Assert.Empty(conflicts);
        Assert.Equal([Tree], _requests);
    }

    [Fact]
    public async Task Api_error_fails_the_check()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new EngineShaderCheck(
                new FakeHttpClientFactory(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))
            ).CheckAsync(Release, [])
        );
    }

    private static AnomalyEngineRelease Release =>
        new(AnomalyEngine.ModdedExes, "2026.12.19", "exes.zip", "", 0, null);

    private Task<List<ShaderStructConflict>> CheckAsync(params ShaderProvider[] providers) =>
        new EngineShaderCheck(
            new FakeHttpClientFactory(request =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                _requests.Add(url);
                return url switch
                {
                    Tree => Ok(
                        """
                        {
                          "tree": [
                            { "path": "gamedata/shaders/r3", "type": "tree" },
                            { "path": "gamedata/shaders/r3/common_iostructs.h", "type": "blob" },
                            { "path": "gamedata/shaders/r3/deffer_detail_w_flat.vs", "type": "blob" },
                            { "path": "src/xrRender/common.h", "type": "blob" }
                          ]
                        }
                        """
                    ),
                    $"{Raw}common_iostructs.h" => Ok(EngineIoStructs),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                };
            })
        ).CheckAsync(Release, providers);

    private static HttpResponseMessage Ok(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content) };
}
