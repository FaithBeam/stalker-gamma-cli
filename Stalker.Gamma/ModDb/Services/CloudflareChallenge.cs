using Stalker.Gamma.Services;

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
                    Cloudflare rejected the clearance from your browser, or it has expired. Open the url above in the same browser as --user-agent, on the same network, pass the challenge again and retry with the new cookie and --resume.
                    See {WikiUrl}
                    """
                    : $"""
                    Cloudflare challenge detected when retrieving: {url}
                    Open the url above in Chrome, Firefox or Safari, pass the challenge and retry with the browser's cookie and User-Agent in --cf-cookie and --user-agent.
                    See {WikiUrl}
                    """
            )
            : html;

    /// <summary>How to pass the challenge in a browser and give the CLI its clearance</summary>
    public const string WikiUrl =
        "https://github.com/FaithBeam/stalker-gamma-cli/wiki/Cloudflare-Turnstile";
}

public class CloudflareChallengeException(string msg) : StopInstallException(msg);
