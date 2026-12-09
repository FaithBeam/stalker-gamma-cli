using LibCurlImpersonate;
using stalker_gamma_cli.Services;

namespace stalker_gamma_cli.Tests;

/// <summary>
/// #15: distro packages depend on the system's 7-Zip and CA certificates instead of shipping
/// resources/7z.so and cacert.pem, so the CLI has to fall back to those.
/// </summary>
public class NativeDependencyPathTests
{
    private static readonly string Bundled7z = Path.Join(
        Path.GetDirectoryName(AppContext.BaseDirectory),
        "resources",
        OperatingSystem.IsWindows() ? "7z.dll" : "7z.so"
    );

    [Fact]
    public void SevenZip_UsesTheEnvironmentVariableFirst()
    {
        var path = SetupUtilitiesService.ResolveSevenZipPath("custom/7z.so", _ => true);

        Assert.Equal(Path.GetFullPath("custom/7z.so"), path);
    }

    [Fact]
    public void SevenZip_UsesTheBundledLibraryWhenItExists()
    {
        var path = SetupUtilitiesService.ResolveSevenZipPath(null, p => p == Bundled7z);

        Assert.Equal(Bundled7z, path);
    }

    [Fact]
    public void SevenZip_LeavesTheSearchToTheLibraryWhenNothingIsBundled()
    {
        var path = SetupUtilitiesService.ResolveSevenZipPath("", _ => false);

        Assert.Null(path);
    }

    [Fact]
    public void CaBundle_UsesTheBundledCacertWhenItExists()
    {
        var path = CaBundle.Resolve("/app/cacert.pem", _ => true);

        Assert.Equal("/app/cacert.pem", path);
    }

    [Fact]
    public void CaBundle_FallsBackToTheSystemBundle()
    {
        // Windows has no system PEM bundle, so only cacert.pem is used there
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = CaBundle.Resolve(
            "/app/cacert.pem",
            p => p == "/etc/pki/tls/certs/ca-bundle.crt"
        );

        Assert.Equal("/etc/pki/tls/certs/ca-bundle.crt", path);
    }

    [Fact]
    public void CaBundle_KeepsTheBundledPathWhenThereIsNoBundleAtAll()
    {
        var path = CaBundle.Resolve("/app/cacert.pem", _ => false);

        Assert.Equal("/app/cacert.pem", path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DnsServers_UsesTheSystemResolverWhenUnset(string? fromEnvironment)
    {
        Assert.Null(CurlDns.Normalize(fromEnvironment));
    }

    [Fact]
    public void DnsServers_PassesTheServersToCurlTrimmed()
    {
        Assert.Equal("1.1.1.1,8.8.8.8:53", CurlDns.Normalize(" 1.1.1.1,8.8.8.8:53\n"));
    }
}
