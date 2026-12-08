using LibCurlImpersonate;
using LibSevenZip;
using Stalker.Gamma.Services;

namespace stalker_gamma_cli.Services;

public class SetupUtilitiesService
{
    /// <summary>Path to a 7-Zip library to use instead of the bundled or system one.</summary>
    public const string SevenZipPathVariable = "STALKER_GAMMA_7Z_PATH";

    /// <inheritdoc cref="CurlDnsException.ServersVariable" />
    public const string CurlDnsServersVariable = CurlDnsException.ServersVariable;

    public void Setup()
    {
        SevenZipLibrary.LibraryPath = ResolveSevenZipPath(
            Environment.GetEnvironmentVariable(SevenZipPathVariable),
            File.Exists
        );
        CurlDns.Servers = CurlDns.Normalize(
            Environment.GetEnvironmentVariable(CurlDnsServersVariable)
        );
    }

    /// <summary>
    /// The 7-Zip library to load: the one in <see cref="SevenZipPathVariable" />, else the one
    /// bundled in resources/, else null so the library searches the system for one, which is
    /// what distro packages that depend on the system's 7-Zip need.
    /// </summary>
    public static string? ResolveSevenZipPath(string? fromEnvironment, Func<string, bool> exists)
    {
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Path.GetFullPath(fromEnvironment);
        }

        var bundled = Path.Join(ResourcesPath, OperatingSystem.IsWindows() ? "7z.dll" : "7z.so");
        return exists(bundled) ? bundled : null;
    }

    private static readonly string ResourcesPath = Path.Join(
        Path.GetDirectoryName(AppContext.BaseDirectory),
        "resources"
    );
}
