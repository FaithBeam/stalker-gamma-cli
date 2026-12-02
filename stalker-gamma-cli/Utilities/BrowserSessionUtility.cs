using LibCurlImpersonate;

namespace stalker_gamma_cli.Utilities;

/// <summary>
/// The browser session ModDB requests are sent as, from --cf-cookie and --user-agent or the
/// environment
/// </summary>
public static class BrowserSessionUtility
{
    /// <summary>
    /// Read when --cf-cookie isn't given, which keeps the cookie out of the command's arguments
    /// where other programs can see it
    /// </summary>
    public const string CookieEnvVar = "STALKER_GAMMA_CF_COOKIE";

    /// <summary>Read when --user-agent isn't given</summary>
    public const string UserAgentEnvVar = "STALKER_GAMMA_USER_AGENT";

    /// <param name="cfCookie">--cf-cookie</param>
    /// <param name="userAgent">--user-agent</param>
    /// <param name="stalkerGammaServerUrl">--stalker-gamma-server-url, which can't be used with a session</param>
    /// <param name="getEnv">Reads an environment variable</param>
    /// <returns>The session, or null when neither the cookie nor User-Agent is given</returns>
    /// <exception cref="CommandValidationException">Only one is given, or they're invalid</exception>
    public static BrowserSession? Resolve(
        string? cfCookie,
        string? userAgent,
        string? stalkerGammaServerUrl,
        Func<string, string?>? getEnv = null
    )
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        cfCookie = NullIfBlank(cfCookie) ?? NullIfBlank(getEnv(CookieEnvVar));
        userAgent = NullIfBlank(userAgent) ?? NullIfBlank(getEnv(UserAgentEnvVar));
        if (cfCookie is null && userAgent is null)
        {
            return null;
        }
        if (cfCookie is null || userAgent is null)
        {
            throw new CommandValidationException(
                $"--cf-cookie and --user-agent must be given together, both from the browser that passed the Cloudflare challenge (or set {CookieEnvVar} and {UserAgentEnvVar})"
            );
        }
        if (!string.IsNullOrWhiteSpace(stalkerGammaServerUrl))
        {
            throw new CommandValidationException(
                "--cf-cookie and --user-agent can't be used with --stalker-gamma-server-url, which sends ModDB requests through the server's own browser"
            );
        }

        try
        {
            return BrowserSession.FromBrowser(userAgent, cfCookie);
        }
        catch (ArgumentException e)
        {
            throw new CommandValidationException(e.Message);
        }
    }

    /// <summary>
    /// The command line with the --cf-cookie value hidden, to log. The cookie lets anyone on the
    /// user's network past Cloudflare as them, and logs are shared in bug reports.
    /// </summary>
    public static IEnumerable<string> RedactCookie(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i].StartsWith($"{CookieOption}=", StringComparison.Ordinal))
            {
                yield return $"{CookieOption}={Redacted}";
            }
            else if (args[i] == CookieOption && i + 1 < args.Count)
            {
                yield return args[i];
                yield return Redacted;
                i++;
            }
            else
            {
                yield return args[i];
            }
        }
    }

    private const string CookieOption = "--cf-cookie";
    private const string Redacted = "<redacted>";

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
