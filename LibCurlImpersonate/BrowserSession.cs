using System.Text.RegularExpressions;

namespace LibCurlImpersonate;

/// <summary>
/// Makes requests look like they come from the browser in which the user passed a Cloudflare
/// challenge, so Cloudflare accepts that browser's clearance cookie. They send the browser's
/// User-Agent and cookies with a TLS and HTTP fingerprint of the same browser. Cloudflare also
/// checks the IP address, so the requests must come from the same network as the browser.
/// </summary>
public sealed partial class BrowserSession
{
    private BrowserSession(
        string impersonation,
        string userAgent,
        string cookie,
        IReadOnlyList<string> warnings
    )
    {
        Impersonation = impersonation;
        UserAgent = userAgent;
        Cookie = cookie;
        Warnings = warnings;
    }

    /// <summary>
    /// The curl-impersonate target closest to the browser, e.g. chrome145. Firefox targets are only
    /// chosen here, for a Firefox User-Agent, never for requests without a session.
    /// </summary>
    public string Impersonation { get; }

    public string UserAgent { get; }

    /// <summary>The Cookie header value, e.g. cf_clearance=abc; other=def</summary>
    public string Cookie { get; }

    /// <summary>
    /// Why Cloudflare might still reject the clearance, e.g. the browser is a newer Chrome than
    /// the one impersonated
    /// </summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>
    /// Creates a session from the browser's User-Agent and Cookie headers, as they appear in its
    /// developer tools
    /// </summary>
    /// <param name="userAgent">The User-Agent, with or without a leading "User-Agent:"</param>
    /// <param name="cookie">
    /// The Cookie header, with or without a leading "Cookie:". A bare value without a name is taken
    /// to be cf_clearance.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A value is empty or spans lines, or the browser can't be impersonated
    /// </exception>
    public static BrowserSession FromBrowser(string userAgent, string cookie)
    {
        userAgent = Clean(userAgent, "User-Agent");
        cookie = Clean(cookie, "Cookie");
        if (!cookie.Contains('='))
        {
            cookie = $"{ClearanceCookie}={cookie}";
        }

        var warnings = new List<string>();
        if (!CookieNames(cookie).Contains(ClearanceCookie))
        {
            warnings.Add(
                $"The cookie has no {ClearanceCookie}, which is the cookie Cloudflare sets once its challenge is passed"
            );
        }

        return new BrowserSession(
            ChooseImpersonation(userAgent, warnings),
            userAgent,
            cookie,
            warnings
        );
    }

    private static string ChooseImpersonation(string userAgent, List<string> warnings)
    {
        if (FirefoxVersionRegex().Match(userAgent) is { Success: true } firefox)
        {
            var target = Nearest(FirefoxTargets, int.Parse(firefox.Groups[1].Value), userAgent);
            AddMismatchWarnings(target, "Firefox", firefox.Groups[1].Value, "Chrome or Safari");
            return target.Name;
        }

        if (ChromeVersionRegex().Match(userAgent) is { Success: true } chrome)
        {
            var target = Nearest(ChromeTargets, int.Parse(chrome.Groups[1].Value), userAgent);
            AddMismatchWarnings(target, "Chrome", chrome.Groups[1].Value, "Firefox or Safari");
            if (OtherChromiumRegex().IsMatch(userAgent))
            {
                warnings.Add(
                    "Your browser isn't Google Chrome, so it's impersonated as Google Chrome. Cloudflare usually still accepts the clearance. If it doesn't, pass the challenge in Google Chrome, Firefox or Safari."
                );
            }
            return target.Name;
        }

        if (
            userAgent.Contains("Safari/")
            && SafariVersionRegex().Match(userAgent) is { Success: true } safari
        )
        {
            var target = Nearest(SafariTargets, int.Parse(safari.Groups[1].Value), userAgent);
            AddMismatchWarnings(target, "Safari", safari.Groups[1].Value, "Chrome or Firefox");
            return target.Name;
        }

        throw new ArgumentException(
            "The User-Agent isn't from a browser that can be impersonated, pass the Cloudflare challenge in Chrome, Firefox or Safari"
        );

        void AddMismatchWarnings(Target target, string browser, string version, string otherBrowser)
        {
            var platform = Platform(userAgent);
            if (
                target.Version.ToString() == version
                && (platform is null || target.Platform is null || platform == target.Platform)
            )
            {
                return;
            }
            warnings.Add(
                $"The nearest browser that can be impersonated is {browser} {target.Version}{(target.Platform is null ? "" : $" on {target.Platform}")}, not your {browser} {version}{(platform is null || target.Platform is null ? "" : $" on {platform}")}. Cloudflare usually still accepts the clearance. If it doesn't, pass the challenge in {otherBrowser} instead."
            );
        }
    }

    /// <summary>
    /// The target with the nearest version, the newer one when it's between two, and of those the
    /// one for the browser's platform. A browser newer than its platform's targets gets the newest
    /// of those, since a newer target would say it's on another platform.
    /// </summary>
    private static Target Nearest(Target[] targets, int version, string userAgent)
    {
        var platform = Platform(userAgent);
        if (
            targets.Where(t => t.Platform == platform).MaxBy(t => t.Version) is { } newest
            && version > newest.Version
        )
        {
            return newest;
        }
        return targets
            .OrderBy(t => Math.Abs(t.Version - version))
            .ThenByDescending(t => t.Version)
            .ThenByDescending(t => t.Platform == platform)
            .First();
    }

    /// <returns>The platform a User-Agent says it's on, null when it's one no target is for</returns>
    private static string? Platform(string userAgent) =>
        userAgent.Contains("iPhone") || userAgent.Contains("iPad") ? null
        : userAgent.Contains("Macintosh") ? MacOs
        : userAgent.Contains("Windows") ? Windows
        : userAgent.Contains("Linux") && !userAgent.Contains("Android") ? "Linux"
        : null;

    private static string Clean(string value, string headerName)
    {
        value = value.Trim();
        if (value.StartsWith($"{headerName}:", StringComparison.OrdinalIgnoreCase))
        {
            value = value[(headerName.Length + 1)..].Trim();
        }
        if (value.Length == 0)
        {
            throw new ArgumentException($"The {headerName} is empty");
        }
        // it's sent as a header line, so a line break would end it early
        if (value.Contains('\r') || value.Contains('\n'))
        {
            throw new ArgumentException($"The {headerName} must be on one line");
        }
        return value;
    }

    private static HashSet<string> CookieNames(string cookie) =>
        cookie
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(pair => pair.Split('=', 2)[0].Trim())
            .ToHashSet(StringComparer.Ordinal);

    private const string ClearanceCookie = "cf_clearance";

    private const string MacOs = "macOS";
    private const string Windows = "Windows";

    /// <param name="Name">The curl-impersonate target</param>
    /// <param name="Version">The browser's major version</param>
    /// <param name="Platform">
    /// The platform its client hints and User-Agent are from, null when the browser looks the same
    /// on every platform
    /// </param>
    private sealed record Target(string Name, int Version, string? Platform);

    // curl-impersonate's targets for recent versions. Its plain chrome targets are on macOS up to
    // 150, then on Windows with a _macos variant. chrome154 is only on macOS.
    private static readonly Target[] ChromeTargets =
    [
        new("chrome154", 154, MacOs),
        new("chrome152", 152, Windows),
        new("chrome152_macos", 152, MacOs),
        new("chrome151", 151, Windows),
        new("chrome151_macos", 151, MacOs),
        new("chrome150", 150, MacOs),
        new("chrome146", 146, MacOs),
        new("chrome145", 145, MacOs),
        new("chrome142", 142, MacOs),
    ];

    // Firefox sends no client hints and has the same TLS and HTTP fingerprint on every platform,
    // and the User-Agent is replaced with the browser's, so its targets fit any platform.
    private static readonly Target[] FirefoxTargets =
    [
        new("firefox160", 160, null),
        new("firefox155", 155, null),
        new("firefox154", 154, null),
        new("firefox153", 153, null),
        new("firefox147", 147, null),
        new("firefox144", 144, null),
        new("firefox135", 135, null),
        new("firefox133", 133, null),
    ];

    private static readonly Target[] SafariTargets =
    [
        new("safari270", 27, MacOs),
        new("safari2601", 26, MacOs),
    ];

    // Firefox for iOS is WebKit and says FxiOS, so it doesn't match
    [GeneratedRegex(@"\bFirefox/(\d+)")]
    private static partial Regex FirefoxVersionRegex();

    [GeneratedRegex(@"\bChrome/(\d+)")]
    private static partial Regex ChromeVersionRegex();

    [GeneratedRegex(@"\bVersion/(\d+)")]
    private static partial Regex SafariVersionRegex();

    // Chromium browsers that add their own name and send their own client hints
    [GeneratedRegex(@"\b(?:Edg|EdgA|OPR|YaBrowser|Vivaldi|SamsungBrowser)/")]
    private static partial Regex OtherChromiumRegex();
}
