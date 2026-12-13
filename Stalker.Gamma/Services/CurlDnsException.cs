using LibCurlImpersonate;

namespace Stalker.Gamma.Services;

/// <summary>
/// curl couldn't resolve a host. Every other request would fail the same way, so the install
/// stops and suggests public DNS servers.
/// </summary>
public class CurlDnsException(CurlException curlException)
    : StopInstallException(CreateMessage(curlException, CurlDns.Servers), curlException)
{
    /// <summary>
    /// DNS servers for curl-impersonate's requests to resolve hosts with instead of the system's
    /// resolver, comma-separated, e.g. "1.1.1.1,8.8.8.8:53".
    /// </summary>
    public const string ServersVariable = "STALKER_GAMMA_CURL_DNS_SERVERS";

    /// <summary>Cloudflare's and Google's public DNS servers</summary>
    public const string SuggestedServers = "1.1.1.1,8.8.8.8";

    internal static string CreateMessage(CurlException curlException, string? servers) =>
        $"""
        {curlException.Message}
        {(
            servers is null
                ? $"Your DNS couldn't resolve the host. Set {ServersVariable} to use Cloudflare's and Google's DNS servers instead, then retry:"
                : $"The DNS servers in {ServersVariable} ({servers}) couldn't resolve the host. Check your internet connection, or set it to Cloudflare's and Google's DNS servers, then retry:"
        )}
          Windows (PowerShell): $env:{ServersVariable} = "{SuggestedServers}"
          Windows (cmd):        set {ServersVariable}={SuggestedServers}
          Linux and macOS:      export {ServersVariable}={SuggestedServers}
        """;
}
