using LibCurlImpersonate;

namespace Stalker.Gamma.ModList;

/// <summary>Gets ModDB's pages one at a time, with a pause between them</summary>
public sealed class ModDbClient(TimeSpan delay)
{
    private const int Attempts = 3;

    public int Requests { get; private set; }

    /// <returns>The page's HTML, null when it doesn't exist</returns>
    /// <exception cref="ModListException">When ModDB can't be reached or challenges it</exception>
    public async Task<string?> FetchAsync(string url, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (Requests++ > 0)
            {
                await Task.Delay(delay * attempt, ct);
            }

            string problem;
            try
            {
                var response = CurlHttp.FetchResponse(url, ct: ct);
                // asking again doesn't help, and every other page would be challenged too
                if (response.Body.Contains("Just a moment..."))
                {
                    throw new ModListException(
                        $"Cloudflare challenged the request ({response.StatusCode}): {url}"
                    );
                }
                if (response.StatusCode == 200)
                {
                    return response.Body;
                }
                if (response.StatusCode == 404)
                {
                    return null;
                }
                problem = $"HTTP {response.StatusCode}";
            }
            catch (CurlException e)
            {
                problem = e.Message;
            }

            if (attempt == Attempts)
            {
                throw new ModListException($"{problem}: {url}");
            }
            Console.Error.WriteLine($"{problem}, trying again: {url}");
        }
    }
}
