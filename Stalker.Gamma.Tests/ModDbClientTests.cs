using LibCurlImpersonate;
using Stalker.Gamma.ModList;

namespace Stalker.Gamma.Tests;

public class ModDbClientTests
{
    private const string Url = "https://www.moddb.com/addons/a";

    private static ModDbClient Client(params (int Status, string Body)[] responses)
    {
        var next = 0;
        return new ModDbClient(
            TimeSpan.Zero,
            (_, _) => new CurlResponse(responses[next].Status, responses[next++].Body)
        );
    }

    [Theory]
    [InlineData(503, "<h1>Opps</h1> Too Many Requests")]
    [InlineData(429, "")]
    [InlineData(403, "<title>Just a moment...</title>")]
    public async Task Stops_when_moddb_does_not_want_the_requests(int status, string body)
    {
        var client = Client((status, body), (200, "page"));

        await Assert.ThrowsAsync<ModListException>(() => client.FetchAsync(Url, default));

        Assert.Equal(1, client.Requests);
    }

    [Fact]
    public async Task Tries_other_errors_again()
    {
        var client = Client((502, ""), (200, "page"));

        Assert.Equal("page", await client.FetchAsync(Url, default));
        Assert.Equal(2, client.Requests);
    }

    [Fact]
    public async Task Returns_null_for_a_missing_page() =>
        Assert.Null(await Client((404, "")).FetchAsync(Url, default));
}
