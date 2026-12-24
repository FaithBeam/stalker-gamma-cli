using LibCurlImpersonate;
using Stalker.Gamma.ModDb.Services;

namespace Stalker.Gamma.Tests;

public class BrowserSessionTests
{
    private const string Chrome145 =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36";

    private const string MacChrome =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{0}.0.0.0 Safari/537.36";

    private const string WindowsChrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{0}.0.0.0 Safari/537.36";

    private const string LinuxChrome =
        "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{0}.0.0.0 Safari/537.36";

    private const string Safari =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/{0} Safari/605.1.15";

    private const string WindowsFirefox =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:{0}.0) Gecko/20100101 Firefox/{0}.0";

    private const string MacFirefox =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10.15; rv:{0}.0) Gecko/20100101 Firefox/{0}.0";

    private const string LinuxFirefox =
        "Mozilla/5.0 (X11; Linux x86_64; rv:{0}.0) Gecko/20100101 Firefox/{0}.0";

    private const string AndroidFirefox =
        "Mozilla/5.0 (Android 15; Mobile; rv:{0}.0) Gecko/{0}.0 Firefox/{0}.0";

    [Theory]
    [InlineData(MacChrome, 154, "chrome154")]
    [InlineData(MacChrome, 152, "chrome152_macos")]
    [InlineData(WindowsChrome, 152, "chrome152")]
    [InlineData(MacChrome, 151, "chrome151_macos")]
    [InlineData(WindowsChrome, 151, "chrome151")]
    [InlineData(MacChrome, 150, "chrome150")]
    [InlineData(MacChrome, 145, "chrome145")]
    public void Chrome_is_impersonated_as_its_version_and_platform(
        string userAgent,
        int major,
        string expected
    )
    {
        var ua = string.Format(userAgent, major);
        var session = BrowserSession.FromBrowser(ua, "cf_clearance=abc");

        Assert.Equal(expected, session.Impersonation);
        Assert.Equal(ua, session.UserAgent);
        Assert.Equal("cf_clearance=abc", session.Cookie);
        Assert.Empty(session.Warnings);
    }

    [Theory]
    [InlineData(MacChrome, 158, "chrome154", "Chrome 154 on macOS, not your Chrome 158 on macOS")]
    [InlineData(
        WindowsChrome,
        154,
        "chrome152",
        "Chrome 152 on Windows, not your Chrome 154 on Windows"
    )]
    [InlineData(
        WindowsChrome,
        158,
        "chrome152",
        "Chrome 152 on Windows, not your Chrome 158 on Windows"
    )]
    [InlineData(MacChrome, 148, "chrome150", "Chrome 150 on macOS")]
    [InlineData(MacChrome, 143, "chrome142", "Chrome 142 on macOS")]
    [InlineData(MacChrome, 120, "chrome142", "Chrome 142 on macOS")]
    [InlineData(
        WindowsChrome,
        146,
        "chrome146",
        "Chrome 146 on macOS, not your Chrome 146 on Windows"
    )]
    [InlineData(
        LinuxChrome,
        152,
        "chrome152",
        "Chrome 152 on Windows, not your Chrome 152 on Linux"
    )]
    public void Other_versions_and_platforms_use_the_nearest_and_warn(
        string userAgent,
        int major,
        string expected,
        string warning
    )
    {
        var session = BrowserSession.FromBrowser(
            string.Format(userAgent, major),
            "cf_clearance=abc"
        );

        Assert.Equal(expected, session.Impersonation);
        var actual = Assert.Single(session.Warnings);
        Assert.Contains(warning, actual);
        Assert.Contains("usually still accepts", actual);
    }

    [Fact]
    public void Edge_is_impersonated_as_chrome_with_a_warning()
    {
        var session = BrowserSession.FromBrowser(
            $"{string.Format(WindowsChrome, 152)} Edg/152.0.0.0",
            "cf_clearance=abc"
        );

        Assert.Equal("chrome152", session.Impersonation);
        Assert.Contains(session.Warnings, w => w.Contains("isn't Google Chrome"));
    }

    [Theory]
    [InlineData("26.1", "safari2601", false)]
    [InlineData("26.0.1", "safari2601", false)]
    [InlineData("27.0", "safari270", false)]
    [InlineData("28.0", "safari270", true)]
    [InlineData("18.4", "safari2601", true)]
    public void Safari_is_impersonated_as_the_nearest_safari(
        string version,
        string expected,
        bool warns
    )
    {
        var session = BrowserSession.FromBrowser(
            string.Format(Safari, version),
            "cf_clearance=abc"
        );

        Assert.Equal(expected, session.Impersonation);
        Assert.Equal(warns, session.Warnings.Count > 0);
    }

    [Theory]
    [InlineData(LinuxFirefox, 160, "firefox160")]
    [InlineData(LinuxFirefox, 155, "firefox155")]
    [InlineData(WindowsFirefox, 153, "firefox153")]
    [InlineData(MacFirefox, 147, "firefox147")]
    [InlineData(LinuxFirefox, 144, "firefox144")]
    [InlineData(AndroidFirefox, 135, "firefox135")]
    public void Firefox_is_impersonated_as_its_version_on_any_platform(
        string userAgent,
        int major,
        string expected
    )
    {
        var ua = string.Format(userAgent, major);
        var session = BrowserSession.FromBrowser(ua, "cf_clearance=abc");

        Assert.Equal(expected, session.Impersonation);
        Assert.Equal(ua, session.UserAgent);
        Assert.Empty(session.Warnings);
    }

    [Theory]
    [InlineData(162, "firefox160", "Firefox 160, not your Firefox 162.")]
    [InlineData(157, "firefox155", "Firefox 155, not your Firefox 157.")]
    [InlineData(150, "firefox153", "Firefox 153, not your Firefox 150.")]
    [InlineData(140, "firefox144", "Firefox 144, not your Firefox 140.")]
    [InlineData(115, "firefox133", "Firefox 133, not your Firefox 115.")]
    public void Other_firefox_versions_use_the_nearest_and_warn(
        int major,
        string expected,
        string warning
    )
    {
        var session = BrowserSession.FromBrowser(
            string.Format(WindowsFirefox, major),
            "cf_clearance=abc"
        );

        Assert.Equal(expected, session.Impersonation);
        var actual = Assert.Single(session.Warnings);
        Assert.Contains(warning, actual);
        Assert.Contains("pass the challenge in Chrome or Safari", actual);
    }

    [Fact]
    public void Firefox_for_ios_is_not_impersonated_as_firefox() =>
        Assert.Throws<ArgumentException>(() =>
            BrowserSession.FromBrowser(
                "Mozilla/5.0 (iPhone; CPU iPhone OS 18_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) FxiOS/147.0 Mobile/15E148 Safari/605.1.15",
                "cf_clearance=abc"
            )
        );

    [Fact]
    public void Unknown_browsers_are_rejected() =>
        Assert.Throws<ArgumentException>(() =>
            BrowserSession.FromBrowser("curl/8.0", "cf_clearance=abc")
        );

    [Fact]
    public void Header_names_pasted_from_dev_tools_are_removed()
    {
        var session = BrowserSession.FromBrowser(
            $"  User-Agent: {Chrome145} ",
            " cookie: cf_clearance=abc; __cf_bm=def "
        );

        Assert.Equal(Chrome145, session.UserAgent);
        Assert.Equal("cf_clearance=abc; __cf_bm=def", session.Cookie);
    }

    [Fact]
    public void A_bare_cookie_value_is_cf_clearance() =>
        Assert.Equal(
            "cf_clearance=abc.def-123",
            BrowserSession.FromBrowser(Chrome145, "abc.def-123").Cookie
        );

    [Fact]
    public void A_cookie_without_cf_clearance_warns() =>
        Assert.Contains(
            BrowserSession.FromBrowser(Chrome145, "__cf_bm=def").Warnings,
            w => w.Contains("cf_clearance")
        );

    [Theory]
    [InlineData("cf_clearance=abc\r\nX-Injected: 1", Chrome145)]
    [InlineData("cf_clearance=abc", Chrome145 + "\nX-Injected: 1")]
    [InlineData("Cookie:", Chrome145)]
    public void Values_that_would_break_the_header_are_rejected(string cookie, string userAgent) =>
        Assert.Throws<ArgumentException>(() => BrowserSession.FromBrowser(userAgent, cookie));

    [Fact]
    public void A_challenge_with_browser_clearance_says_it_was_rejected()
    {
        var e = Assert.Throws<CloudflareChallengeException>(() =>
            CloudflareChallenge.ThrowIfChallenged(
                "<title>Just a moment...</title>",
                "https://www.moddb.com/x",
                usedBrowserClearance: true
            )
        );
        Assert.Contains("rejected the clearance", e.Message);
        // alone at the end of the line, to copy into a browser
        Assert.EndsWith(
            "retrieving: https://www.moddb.com/x",
            e.Message.Split('\n')[0].TrimEnd('\r')
        );
        Assert.Contains(CloudflareChallenge.WikiUrl, e.Message);
    }

    [Fact]
    public void A_challenge_without_browser_clearance_suggests_passing_it()
    {
        var e = Assert.Throws<CloudflareChallengeException>(() =>
            CloudflareChallenge.ThrowIfChallenged(
                "<title>Just a moment...</title>",
                "https://www.moddb.com/x"
            )
        );
        Assert.Contains("--cf-cookie", e.Message);
        // alone at the end of the line, to copy into a browser
        Assert.EndsWith(
            "retrieving: https://www.moddb.com/x",
            e.Message.Split('\n')[0].TrimEnd('\r')
        );
        Assert.Contains(CloudflareChallenge.WikiUrl, e.Message);
    }
}
