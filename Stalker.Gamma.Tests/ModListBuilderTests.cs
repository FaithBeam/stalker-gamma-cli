using Stalker.Gamma.ModList;

namespace Stalker.Gamma.Tests;

public class ModListBuilderTests
{
    private const string ModDb = "https://www.moddb.com";
    private const string Md5 = "0f4256c9545fbbeda475f82796274d98";

    private readonly Dictionary<string, string> _pages = [];
    private readonly List<string> _fetched = [];

    private Task<List<string>> Build(string list, params string[] only) =>
        new ModListBuilder(
            (url, _) =>
            {
                _fetched.Add(url);
                return Task.FromResult(_pages.GetValueOrDefault(url));
            }
        ).BuildAsync(list, only.Length == 0 ? null : only.ToHashSet());

    private static string Page(string url, string id, string file, string md5 = Md5) =>
        $"""
            <html><head><meta property="og:url" content="{url}" /></head><body>
            <a href="/addons">Addons</a>
            <div class="table tablemenu">
            <div class="row clear"><h5>Filename</h5>
            <span class="summary">
                {file}   </span></div>
            <div class="row clear"><h5>MD5 Hash</h5> <span class="summary"> {md5} </span></div>
            </div><a href="/addons/start/{id}">Download now</a></body></html>
            """;

    [Fact]
    public async Task Adds_the_file_name_and_md5()
    {
        _pages[$"{ModDb}/addons/a"] = Page($"{ModDb}/mods/m/addons/a", "1", "A &amp; B.zip");

        var lines = await Build($"{ModDb}/addons/start/1\t0 \t - Me\t A\t{ModDb}/addons/a\n");

        Assert.Equal(
            [$"{ModDb}/addons/start/1\t0\t - Me\t A\t{ModDb}/mods/m/addons/a\tA & B.zip\t{Md5}"],
            lines
        );
    }

    [Fact]
    public async Task Keeps_lines_that_are_not_from_moddb()
    {
        const string list =
            " Audio\nhttps://github.com/a/b.zip\t0\t - Me\t B\thttps://github.com/a\tb.zip\tabc";

        Assert.Equal(list.Split('\n'), await Build(list));
        Assert.Empty(_fetched);
    }

    [Theory]
    [InlineData($"\t{ModDb}/addons/wrong")]
    [InlineData($"\t{ModDb}/addons/gone")]
    [InlineData("\t")]
    [InlineData("")]
    public async Task Uses_the_page_of_the_download_when_the_list_has_another(string pageColumn)
    {
        _pages[$"{ModDb}/addons/wrong"] = Page($"{ModDb}/addons/wrong", "2", "wrong.zip");
        _pages[$"{ModDb}/addons/start/1"] =
            $"""<link rel="canonical" href="{ModDb}/addons/right" />""";
        _pages[$"{ModDb}/addons/right"] = Page($"{ModDb}/addons/right", "1", "right.zip");

        var line = Assert.Single(await Build($"{ModDb}/addons/start/1\t0\t - Me\t A{pageColumn}"));

        Assert.EndsWith($"\t{ModDb}/mods/stalker-anomaly/addons/right\tright.zip\t{Md5}", line);
    }

    [Fact]
    public async Task Fetches_an_address_without_its_last_slash()
    {
        _pages[$"{ModDb}/addons/a"] = Page($"{ModDb}/addons/a", "1", "a.zip");

        await Build($"{ModDb}/addons/start/1\t0\t - Me\t A\t {ModDb}/addons/a/ ");

        Assert.Equal([$"{ModDb}/addons/a"], _fetched);
    }

    [Fact]
    public async Task Fetches_an_addon_once()
    {
        _pages[$"{ModDb}/addons/a"] = Page($"{ModDb}/addons/a", "1", "a.zip");
        var line = $"{ModDb}/addons/start/1\t0\t - Me\t A\t{ModDb}/addons/a";

        Assert.Equal(2, (await Build($"{line}\n{line}")).Count);
        Assert.Single(_fetched);
    }

    [Fact]
    public async Task Fails_with_every_incomplete_line()
    {
        _pages[$"{ModDb}/addons/a"] = Page($"{ModDb}/addons/a", "1", "a.zip", md5: "");

        var e = await Assert.ThrowsAsync<ModListException>(() =>
            Build(
                $"{ModDb}/addons/start/1\t0\t - Me\t A\t{ModDb}/addons/a\n{ModDb}/addons/start/2\t0\t - Me\t B\t{ModDb}/addons/b"
            )
        );
        Assert.Contains("2 lines are incomplete", e.Message);
        Assert.Contains("MD5", e.Message);
        Assert.Contains($"{ModDb}/addons/start/2 doesn't exist", e.Message);
    }

    [Fact]
    public async Task Only_returns_the_lines_asked_for()
    {
        _pages[$"{ModDb}/addons/a"] = Page($"{ModDb}/addons/a", "1", "a.zip");

        var lines = await Build(
            $" Audio\n{ModDb}/addons/start/1\t0\t - Me\t A\t{ModDb}/addons/a\n{ModDb}/addons/start/12\t0\t - Me\t B\t{ModDb}/addons/b",
            "1"
        );

        Assert.Single(lines);
        Assert.Single(_fetched);
    }

    [Fact]
    public async Task Keeps_an_address_that_is_not_on_moddb()
    {
        _pages[$"{ModDb}/addons/start/1"] =
            $"""<link rel="canonical" href="{ModDb}/addons/placeholder" />""";
        _pages[$"{ModDb}/addons/placeholder"] = Page($"{ModDb}/addons/placeholder", "1", "p.zip");

        var line = Assert.Single(
            await Build($"{ModDb}/addons/start/1\t0\t - Me\t A\thttps://github.com/a/b")
        );

        Assert.EndsWith($"\thttps://github.com/a/b\tp.zip\t{Md5}", line);
    }

    [Theory]
    [InlineData("Audio\r\nl\ti\t- Me\tA\turl\tz\tm \n", 0, 0)]
    [InlineData("Audio\nl\ti\t- Me\tA\tother\tz\tm", 0, 1)]
    [InlineData("Audio\nl\ti\t- Me\tA\turl\tz\tother", 1, 0)]
    [InlineData("Audio", 1, 0)]
    [InlineData("Audio\nl\ti\t- Me\tA\turl\tz\tm\nmore", 1, 0)]
    public void Compares_lists(string other, int differences, int addresses)
    {
        var comparison = ModListComparer.Compare([" Audio", "l\ti\t - Me\t A\turl\tz\tm"], other);

        Assert.Equal(differences, comparison.Differences.Count);
        Assert.Equal(addresses, comparison.Addresses.Count);
    }

    [Fact]
    public void Compares_only_the_lines_asked_for()
    {
        var line = $"{ModDb}/addons/start/1\t0";

        var comparison = ModListComparer.Compare(
            [line],
            $"Audio\n{line}\n{ModDb}/addons/start/2\t0",
            new HashSet<string> { "1" }
        );

        Assert.Empty(comparison.Differences);
    }
}
