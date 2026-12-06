namespace LibCurlImpersonate;

/// <summary>
/// Finds the CA certificates curl verifies servers with. Kept out of <see cref="CurlHttp" />,
/// whose static constructor loads libcurl-impersonate.
/// </summary>
public static class CaBundle
{
    /// <summary>
    /// Where Linux distros and macOS keep the system's CA certificates as one PEM bundle.
    /// </summary>
    private static readonly string[] SystemBundles =
    [
        "/etc/ssl/certs/ca-certificates.crt", // Debian, Ubuntu, Arch, Gentoo
        "/etc/pki/tls/certs/ca-bundle.crt", // Fedora, RHEL
        "/etc/pki/ca-trust/extracted/pem/tls-ca-bundle.pem", // Fedora, RHEL
        "/etc/ssl/ca-bundle.pem", // openSUSE
        "/etc/ssl/cert.pem", // Alpine, macOS
    ];

    /// <summary>
    /// cacert.pem next to the executable, else the system's bundle, so distro packages don't
    /// have to ship one. When there's neither, the bundled path is still returned so curl fails
    /// with CURLE_SSL_CACERT_BADFILE.
    /// </summary>
    public static string Resolve(string bundled, Func<string, bool> exists)
    {
        if (exists(bundled) || OperatingSystem.IsWindows())
        {
            return bundled;
        }

        return SystemBundles.FirstOrDefault(exists) ?? bundled;
    }
}
