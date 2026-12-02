namespace Stalker.Gamma.ModDb.Services;

public static class CloudflareChallenge
{
    /// <param name="html">The response body</param>
    /// <param name="url">The url requested</param>
    /// <param name="usedBrowserClearance">
    /// Whether the request carried the clearance cookie from the user's browser, so it was
    /// rejected or has expired
    /// </param>
    public static string ThrowIfChallenged(
        string html,
        string url,
        bool usedBrowserClearance = false
    ) =>
        html.Contains("Just a moment...")
            ? throw new CloudflareChallengeException(
                usedBrowserClearance
                    ? $"""
                    Cloudflare challenge detected when retrieving: {url}
                    Cloudflare rejected the clearance from your browser, or it has expired. Pass the challenge again at https://www.moddb.com and copy the new cookie, from the same network and in the same browser as --user-agent, then retry with --resume.
                    """
                    : $"""
                    Cloudflare challenge detected when retrieving: {url}
                    Pass the challenge at https://www.moddb.com in Chrome or Safari and retry with --cf-cookie and --user-agent, use a VPN to another country, or visit https://github.com/FaithBeam/stalker-gamma-cli/wiki/Stalker-GAMMA-Server
                    """
            )
            : html;
}

public class CloudflareChallengeException(string msg) : Exception(msg);
