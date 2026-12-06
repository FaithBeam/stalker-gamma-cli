using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.Tests;

/// <summary>
/// The Anomaly repack from the mirror is checked against its MD5 as it downloads
/// </summary>
public class AnomalyInstallerMirrorTests : IDisposable
{
    private const string Url = "https://example.invalid/anomaly.7z";
    private const int Attempts = 3;
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("0123456789abcdefghij");
    private static readonly string ContentMd5 = Convert.ToHexStringLower(MD5.HashData(Content));

    private readonly TempDir _dir = new();
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly List<Exception> _failures = [];

    private string DownloadPath => _dir.Join("anomaly.7z");
    private string PartialPath => $"{DownloadPath}.part";

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Matching_download_is_moved_into_place()
    {
        using var hc = Server(_ => Ok(Content));

        Assert.True(await DownloadAsync(hc, ContentMd5));

        Assert.Single(_requests);
        Assert.Equal(Content, await File.ReadAllBytesAsync(DownloadPath));
        Assert.False(File.Exists(PartialPath));
        Assert.Empty(_failures);
    }

    [Fact]
    public async Task Md5_is_compared_ignoring_case()
    {
        using var hc = Server(_ => Ok(Content));

        Assert.True(await DownloadAsync(hc, ContentMd5.ToUpperInvariant()));
    }

    [Fact]
    public async Task Mismatching_download_falls_back_without_downloading_it_again()
    {
        using var hc = Server(_ => Ok(Content));

        Assert.False(await DownloadAsync(hc, "deadbeefdeadbeefdeadbeefdeadbeef"));

        // a retry would get the same file from the mirror
        Assert.Single(_requests);
        Assert.False(File.Exists(DownloadPath));
        Assert.False(File.Exists(PartialPath));
        // so the warning can say why ModDB is used instead
        Assert.IsType<DownloadFileFastMd5MismatchException>(Assert.Single(_failures));
    }

    [Fact]
    public async Task Dropped_connection_is_retried_from_where_it_stopped()
    {
        using var hc = Server(request =>
            request.Headers.Range is { } range
                ? Partial(Content, (int)range.Ranges.Single().From!.Value)
                : Ok(new DroppingStream(Content[..5]), Content.Length)
        );

        Assert.True(await DownloadAsync(hc, ContentMd5));

        Assert.Equal(2, _requests.Count);
        Assert.Equal(5, _requests[1].Headers.Range!.Ranges.Single().From);
        Assert.Equal(Content, await File.ReadAllBytesAsync(DownloadPath));
    }

    [Fact]
    public async Task Partial_file_from_a_previous_run_is_continued_and_hashed_whole()
    {
        await File.WriteAllBytesAsync(PartialPath, Content[..12]);
        using var hc = Server(request =>
            Partial(Content, (int)request.Headers.Range!.Ranges.Single().From!.Value)
        );

        Assert.True(await DownloadAsync(hc, ContentMd5));

        Assert.Equal(Content, await File.ReadAllBytesAsync(DownloadPath));
    }

    [Fact]
    public async Task Download_that_keeps_failing_falls_back_after_every_attempt()
    {
        using var hc = Server(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        Assert.False(await DownloadAsync(hc, ContentMd5));

        Assert.Equal(Attempts, _requests.Count);
        Assert.False(File.Exists(PartialPath));
        Assert.Single(_failures);
    }

    [Fact]
    public async Task Cancelled_download_keeps_its_partial_file_for_the_next_run()
    {
        var stream = new StallingStream(Content[..5]);
        using var hc = Server(_ => Ok(stream, Content.Length));
        using var cts = new CancellationTokenSource();

        var download = DownloadAsync(hc, ContentMd5, cts.Token);
        // cancel once the 5 bytes are written, not after a fixed delay, which a slow machine
        // can reach before the download has written anything
        await stream.Stalled.WaitAsync(TimeSpan.FromSeconds(30));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

        Assert.Equal(5, new FileInfo(PartialPath).Length);
        // cancelling isn't a failure to warn about
        Assert.Empty(_failures);
    }

    private Task<bool> DownloadAsync(
        HttpClient hc,
        string md5,
        CancellationToken cancellationToken = default
    ) =>
        AnomalyInstaller.TryDownloadFromMirrorAsync(
            hc,
            Url,
            PartialPath,
            DownloadPath,
            md5,
            _ => { },
            Attempts,
            _failures.Add,
            cancellationToken
        );

    private HttpClient Server(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(
            new Handler(request =>
            {
                _requests.Add(request);
                return respond(request);
            })
        );

    private static HttpResponseMessage Ok(byte[] content) =>
        Ok(new MemoryStream(content), content.Length);

    private static HttpResponseMessage Ok(Stream content, long length)
    {
        var body = new StreamContent(content);
        body.Headers.ContentLength = length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
    }

    private static HttpResponseMessage Partial(byte[] content, int from)
    {
        var body = new ByteArrayContent(content[from..]);
        body.Headers.ContentLength = content.Length - from;
        body.Headers.ContentRange = new ContentRangeHeaderValue(
            from,
            content.Length - 1,
            content.Length
        );
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = body };
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    /// <summary>
    /// Returns some bytes, then fails like a dropped connection
    /// </summary>
    private sealed class DroppingStream(byte[] before) : MemoryStream(before)
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            var read = Read(buffer.Span);
            return read > 0
                ? ValueTask.FromResult(read)
                : ValueTask.FromException<int>(new IOException("Connection reset"));
        }
    }

    /// <summary>
    /// Returns some bytes, then waits for data that never comes
    /// </summary>
    private sealed class StallingStream(byte[] before) : MemoryStream(before)
    {
        private readonly TaskCompletionSource _stalled = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        /// <summary>
        /// Completes when the reader has had every byte and is waiting for more. The download
        /// writes each chunk before reading the next, so they're in its file by then.
        /// </summary>
        public Task Stalled => _stalled.Task;

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            var read = Read(buffer.Span);
            if (read > 0)
            {
                return read;
            }
            _stalled.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
