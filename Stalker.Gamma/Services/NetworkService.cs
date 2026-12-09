using System.Net;
using LibCurlImpersonate;
using Stalker.Gamma.ModDb.Services;
using Stalker.Gamma.Proxies;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.Services;

/// <param name="browserSession">
/// Sent with curl's requests so Cloudflare accepts the clearance the user got in their browser
/// </param>
public class NetworkService(
    IHttpClientFactory hcf,
    StalkerGammaServerProxy stalkerGammaServerProxy,
    bool useCurl,
    BrowserSession? browserSession = null
)
{
    public async Task<Dictionary<string, string>> GetHeadersAsync(
        string url,
        CancellationToken cancellationToken = default
    ) =>
        useCurl
            ? await RunCurlAsync(
                () =>
                    CurlHttp.GetHeaders(
                        url,
                        http3: true,
                        ct: cancellationToken,
                        session: browserSession
                    ),
                cancellationToken
            )
            : (await stalkerGammaServerProxy.GetHeadersAsync(url, cancellationToken)).ToDictionary(
                x => x.Key,
                x => x.Value.ToString()!
            );

    public async Task DownloadFileAsync(
        string url,
        string pathToDownloads,
        string fileName,
        Action<DownloadProgress>? onProgress = null,
        CancellationToken cancellationToken = default,
        string? expectedMd5 = null
    )
    {
        await DownloadFileFast.DownloadAsync(
            _dlAddonHc,
            url,
            Path.Join(pathToDownloads, fileName),
            onProgress,
            cancellationToken,
            expectedMd5: expectedMd5
        );
    }

    public async Task<string> GetStringAsync(
        string url,
        CancellationToken cancellationToken = default
    )
    {
        if (!useCurl)
        {
            return CloudflareChallenge.ThrowIfChallenged(
                await stalkerGammaServerProxy.GetStringAsync(url, cancellationToken),
                url
            );
        }

        var response = await RunCurlAsync(
            () =>
                CurlHttp.FetchResponse(
                    url,
                    http3: true,
                    ct: cancellationToken,
                    session: browserSession
                ),
            cancellationToken
        );
        // Cloudflare serves its challenge with an error status, so check for it first to report it as one
        CloudflareChallenge.ThrowIfChallenged(
            response.Body,
            url,
            usedBrowserClearance: browserSession is not null
        );
        if (response.StatusCode >= 400)
        {
            throw new HttpRequestException(
                $"Request to {url} failed with HTTP status {response.StatusCode}",
                null,
                (HttpStatusCode)response.StatusCode
            );
        }
        return response.Body;
    }

    /// <exception cref="CurlDnsException">curl couldn't resolve the host</exception>
    private static Task<T> RunCurlAsync<T>(Func<T> request, CancellationToken cancellationToken) =>
        Task.Run(
            () =>
            {
                try
                {
                    return request();
                }
                catch (CurlException e) when (e.CouldntResolveHost)
                {
                    throw new CurlDnsException(e);
                }
            },
            cancellationToken
        );

    private readonly HttpClient _dlAddonHc = hcf.CreateClient("dlAddon");
}
