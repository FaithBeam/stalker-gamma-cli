using LibCurlImpersonate;
using Stalker.Gamma.Services;

namespace Stalker.Gamma.Tests;

public class CurlDnsExceptionTests
{
    private static readonly CurlException CouldntResolve = new(
        6,
        "https://www.moddb.com/downloads/start/123",
        "Request to https://www.moddb.com/downloads/start/123 failed: Could not resolve hostname (curl error 6)"
    );

    [Fact]
    public void Couldnt_resolve_host_is_recognized()
    {
        Assert.True(CouldntResolve.CouldntResolveHost);
        Assert.False(new CurlException(7, "https://x", "couldn't connect").CouldntResolveHost);
    }

    [Fact]
    public void Suggests_Cloudflare_and_Google_DNS_servers()
    {
        var message = CurlDnsException.CreateMessage(CouldntResolve, servers: null);

        Assert.Contains(CouldntResolve.Message, message);
        Assert.Contains(
            $"$env:STALKER_GAMMA_CURL_DNS_SERVERS = \"1.1.1.1,8.8.8.8\"",
            message
        );
        Assert.Contains("set STALKER_GAMMA_CURL_DNS_SERVERS=1.1.1.1,8.8.8.8", message);
        Assert.Contains("export STALKER_GAMMA_CURL_DNS_SERVERS=1.1.1.1,8.8.8.8", message);
    }

    [Fact]
    public void Names_the_servers_that_failed_when_they_were_set()
    {
        var message = CurlDnsException.CreateMessage(CouldntResolve, servers: "9.9.9.9");

        Assert.Contains("STALKER_GAMMA_CURL_DNS_SERVERS (9.9.9.9) couldn't resolve", message);
        Assert.Contains("export STALKER_GAMMA_CURL_DNS_SERVERS=1.1.1.1,8.8.8.8", message);
    }

    [Fact]
    public void Stops_the_install()
    {
        Assert.IsAssignableFrom<StopInstallException>(new CurlDnsException(CouldntResolve));
    }
}
