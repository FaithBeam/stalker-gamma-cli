namespace LibCurlImpersonate;

/// <summary>
/// The DNS servers curl resolves hosts with. Kept out of <see cref="CurlHttp" />, whose static
/// constructor loads libcurl-impersonate.
/// </summary>
public static class CurlDns
{
    /// <summary>
    /// Comma-separated servers in curl's CURLOPT_DNS_SERVERS format, e.g.
    /// "1.1.1.1,8.8.8.8:53,[2606:4700:4700::1111]", or null for the system's resolver.
    /// </summary>
    public static string? Servers { get; set; }

    /// <summary>The servers to use: the trimmed value, or null when it's missing or blank.</summary>
    public static string? Normalize(string? servers) =>
        string.IsNullOrWhiteSpace(servers) ? null : servers.Trim();
}
