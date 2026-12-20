namespace Stalker.Gamma.Tests;

/// <summary>
/// Answers every request of the clients it creates with <paramref name="respond"/>
/// </summary>
internal sealed class FakeHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage> respond)
    : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new Handler(respond));

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            return respond(request);
        }
    }
}
