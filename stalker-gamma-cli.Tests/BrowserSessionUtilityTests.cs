using stalker_gamma_cli.Utilities;

namespace stalker_gamma_cli.Tests;

public class BrowserSessionUtilityTests
{
    private const string Chrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36";

    private static Func<string, string?> Env(params (string Name, string Value)[] vars) =>
        name => vars.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void Nothing_given_is_no_session() =>
        Assert.Null(BrowserSessionUtility.Resolve(null, null, null, Env()));

    [Fact]
    public void Options_make_a_session()
    {
        var session = BrowserSessionUtility.Resolve("cf_clearance=abc", Chrome, null, Env());

        Assert.NotNull(session);
        Assert.Equal("cf_clearance=abc", session.Cookie);
        Assert.Equal(Chrome, session.UserAgent);
    }

    [Fact]
    public void Environment_variables_are_used_without_options()
    {
        var session = BrowserSessionUtility.Resolve(
            null,
            null,
            null,
            Env(
                (BrowserSessionUtility.CookieEnvVar, "cf_clearance=env"),
                (BrowserSessionUtility.UserAgentEnvVar, Chrome)
            )
        );

        Assert.Equal("cf_clearance=env", session?.Cookie);
    }

    [Fact]
    public void Options_override_environment_variables() =>
        Assert.Equal(
            "cf_clearance=option",
            BrowserSessionUtility
                .Resolve(
                    "cf_clearance=option",
                    null,
                    null,
                    Env(
                        (BrowserSessionUtility.CookieEnvVar, "cf_clearance=env"),
                        (BrowserSessionUtility.UserAgentEnvVar, Chrome)
                    )
                )
                ?.Cookie
        );

    [Theory]
    [InlineData("cf_clearance=abc", null)]
    [InlineData(null, Chrome)]
    [InlineData("cf_clearance=abc", "  ")]
    public void Only_one_is_rejected(string? cookie, string? userAgent)
    {
        var e = Assert.Throws<CommandValidationException>(() =>
            BrowserSessionUtility.Resolve(cookie, userAgent, null, Env())
        );
        Assert.Contains("together", e.Message);
    }

    [Fact]
    public void The_server_url_is_rejected_with_a_session() =>
        Assert.Throws<CommandValidationException>(() =>
            BrowserSessionUtility.Resolve(
                "cf_clearance=abc",
                Chrome,
                "http://localhost:5000",
                Env()
            )
        );

    [Fact]
    public void An_unsupported_browser_is_a_validation_error()
    {
        var e = Assert.Throws<CommandValidationException>(() =>
            BrowserSessionUtility.Resolve(
                "cf_clearance=abc",
                "Mozilla/5.0 (X11; Linux x86_64; rv:147.0) Gecko/20100101 Firefox/147.0",
                null,
                Env()
            )
        );
        Assert.Contains("Firefox", e.Message);
    }

    [Fact]
    public void The_cookie_option_is_redacted_for_the_log() =>
        Assert.Equal(
            [
                "full-install",
                "--cf-cookie",
                "<redacted>",
                "--user-agent",
                "UA",
                "--cf-cookie=<redacted>",
                "--resume",
            ],
            BrowserSessionUtility.RedactCookie([
                "full-install",
                "--cf-cookie",
                "cf_clearance=secret",
                "--user-agent",
                "UA",
                "--cf-cookie=cf_clearance=secret",
                "--resume",
            ])
        );

    [Fact]
    public void Arguments_without_a_cookie_are_unchanged() =>
        Assert.Equal(
            ["update", "apply", "--cf-cookie"],
            BrowserSessionUtility.RedactCookie(["update", "apply", "--cf-cookie"])
        );
}
