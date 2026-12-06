using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.Tests;

public class DownloadFileFastTests : IDisposable
{
    private const string Url = "https://example.invalid/addon.zip";
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("0123456789abcdefghij");

    private readonly TempDir _dir = new();
    private string Destination => _dir.Join("downloads", "addon.zip");

    public DownloadFileFastTests() => Directory.CreateDirectory(_dir.Join("downloads"));

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Downloads_to_the_path_and_leaves_no_partial_file()
    {
        using var hc = FakeServer.Respond(_ => FakeServer.Ok(Content));

        await DownloadFileFast.DownloadAsync(hc, Url, Destination);

        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
    }

    [Fact]
    public async Task Interrupted_download_never_leaves_a_truncated_archive()
    {
        // the connection drops after 5 bytes
        using var hc = FakeServer.Respond(_ =>
            FakeServer.Ok(new FailingStream(Content[..5]), Content.Length)
        );

        await Assert.ThrowsAsync<DownloadFileFastException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination)
        );

        // a truncated file at the archive's path would look like a finished download next time
        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
    }

    [Fact]
    public async Task Interrupted_download_keeps_the_previous_archive()
    {
        await File.WriteAllTextAsync(Destination, "previous version");
        using var hc = FakeServer.Respond(_ =>
            FakeServer.Ok(new FailingStream(Content[..5]), Content.Length)
        );

        await Assert.ThrowsAsync<DownloadFileFastException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination)
        );

        Assert.Equal("previous version", await File.ReadAllTextAsync(Destination));
    }

    [Fact]
    public async Task Http_error_is_reported_with_the_url()
    {
        using var hc = FakeServer.Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var e = await Assert.ThrowsAsync<DownloadFileFastException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination)
        );

        Assert.Contains(Url, e.Message);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Cancelling_throws_and_cleans_up()
    {
        using var hc = FakeServer.Respond(_ => FakeServer.Ok(Content));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination, cancellationToken: cts.Token)
        );

        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
    }

    [Fact]
    public async Task Reports_progress_ending_at_complete()
    {
        using var hc = FakeServer.Respond(_ => FakeServer.Ok(Content));
        List<DownloadProgress> progress = [];

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, onProgress: progress.Add);

        Assert.NotEmpty(progress);
        Assert.Equal(new DownloadProgress(Content.Length, Content.Length), progress[^1]);
        Assert.Equal(1.0, progress[^1].Percent);
    }

    [Fact]
    public async Task Progress_percent_is_unknown_without_a_content_length()
    {
        // GitHub streams archive zips without a Content-Length
        using var hc = FakeServer.Respond(_ =>
            FakeServer.Ok(new MemoryStream(Content), length: null)
        );
        List<DownloadProgress> progress = [];

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, onProgress: progress.Add);

        Assert.Null(progress[0].Percent);
        Assert.Equal(1.0, progress[^1].Percent);
    }

    [Fact]
    public async Task Resume_asks_for_the_rest_and_appends_it()
    {
        await File.WriteAllBytesAsync(Destination, Content[..8]);
        HttpRequestMessage? sent = null;
        using var hc = FakeServer.Respond(req =>
        {
            sent = req;
            var response = FakeServer.Ok(Content[8..]);
            response.StatusCode = HttpStatusCode.PartialContent;
            return response;
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resume: true);

        Assert.Equal("bytes=8-", sent!.Headers.Range!.ToString());
        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Resume_starts_over_when_the_server_ignores_the_range()
    {
        await File.WriteAllBytesAsync(Destination, Content[..8]);
        using var hc = FakeServer.Respond(_ => FakeServer.Ok(Content));

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resume: true);

        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Resume_of_a_complete_file_keeps_it()
    {
        await File.WriteAllBytesAsync(Destination, Content);
        using var hc = FakeServer.Respond(_ => new HttpResponseMessage(
            HttpStatusCode.RequestedRangeNotSatisfiable
        ));
        List<DownloadProgress> progress = [];

        await DownloadFileFast.DownloadAsync(
            hc,
            Url,
            Destination,
            onProgress: progress.Add,
            resume: true
        );

        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
        Assert.Equal(1.0, Assert.Single(progress).Percent);
    }

    private static readonly string ContentMd5 = Convert.ToHexStringLower(
        System.Security.Cryptography.MD5.HashData(Content)
    );

    [Fact]
    public async Task Download_matching_its_md5_is_kept()
    {
        using var hc = FakeServer.Respond(_ => FakeServer.Ok(Content));

        await DownloadFileFast.DownloadAsync(
            hc,
            Url,
            Destination,
            expectedMd5: ContentMd5.ToUpperInvariant()
        );

        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
    }

    [Fact]
    public async Task Download_not_matching_its_md5_throws_and_leaves_nothing()
    {
        using var hc = FakeServer.Respond(_ => FakeServer.Ok(Content));

        var e = await Assert.ThrowsAsync<DownloadFileFastMd5MismatchException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination, expectedMd5: "deadbeef")
        );

        Assert.Contains(Url, e.Message);
        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
    }

    [Fact]
    public async Task Interrupted_download_with_an_md5_keeps_its_partial_file()
    {
        using var hc = FakeServer.Respond(_ =>
            FakeServer.Ok(new FailingStream(Content[..5]), Content.Length)
        );

        await Assert.ThrowsAsync<DownloadFileFastException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination, expectedMd5: ContentMd5)
        );

        Assert.False(File.Exists(Destination));
        Assert.Equal(Content[..5], await File.ReadAllBytesAsync($"{Destination}.part"));
    }

    [Fact]
    public async Task Download_with_an_md5_continues_its_partial_file()
    {
        await File.WriteAllBytesAsync($"{Destination}.part", Content[..8]);
        HttpRequestMessage? sent = null;
        using var hc = FakeServer.Respond(req =>
        {
            sent = req;
            var response = FakeServer.Ok(Content[8..]);
            response.StatusCode = HttpStatusCode.PartialContent;
            return response;
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, expectedMd5: ContentMd5);

        Assert.Equal("bytes=8-", sent!.Headers.Range!.ToString());
        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
    }

    [Fact]
    public async Task Continued_partial_file_from_another_archive_fails_its_md5_and_is_deleted()
    {
        // left over from an older version of the archive with the same name
        await File.WriteAllBytesAsync($"{Destination}.part", "stale!!!"u8.ToArray());
        using var hc = FakeServer.Respond(_ =>
        {
            var response = FakeServer.Ok(Content[8..]);
            response.StatusCode = HttpStatusCode.PartialContent;
            return response;
        });

        await Assert.ThrowsAsync<DownloadFileFastMd5MismatchException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination, expectedMd5: ContentMd5)
        );

        // so the retry starts over
        Assert.False(File.Exists($"{Destination}.part"));
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Complete_partial_file_matching_its_md5_is_moved_into_place()
    {
        await File.WriteAllBytesAsync($"{Destination}.part", Content);
        using var hc = FakeServer.Respond(_ => new HttpResponseMessage(
            HttpStatusCode.RequestedRangeNotSatisfiable
        ));

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, expectedMd5: ContentMd5);

        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Partial_file_is_not_continued_without_an_md5()
    {
        await File.WriteAllBytesAsync($"{Destination}.part", Content[..8]);
        HttpRequestMessage? sent = null;
        using var hc = FakeServer.Respond(req =>
        {
            sent = req;
            return FakeServer.Ok(Content);
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination);

        Assert.Null(sent!.Headers.Range);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Stalled_download_fails_instead_of_hanging()
    {
        // the connection goes quiet after 5 bytes without being closed
        using var hc = FakeServer.Respond(_ =>
            FakeServer.Ok(new StallingStream(Content[..5]), Content.Length)
        );

        var e = await Assert.ThrowsAsync<DownloadFileFastException>(() =>
            DownloadFileFast.DownloadAsync(
                hc,
                Url,
                Destination,
                stallTimeout: TimeSpan.FromMilliseconds(100)
            )
        );

        Assert.IsType<TimeoutException>(e.InnerException);
        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
    }

    [Fact]
    public async Task Cancelling_a_stalled_download_throws_a_cancellation()
    {
        using var hc = FakeServer.Respond(_ =>
            FakeServer.Ok(new StallingStream(Content[..5]), Content.Length)
        );
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DownloadFileFast.DownloadAsync(
                hc,
                Url,
                Destination,
                cancellationToken: cts.Token,
                stallTimeout: TimeSpan.FromMinutes(5)
            )
        );
    }

    private const string ETag = "\"v1\"";

    /// <summary>
    /// Drops the connection after 5 bytes of a 200 with <paramref name="eTag"/>, leaving a partial file
    /// </summary>
    private async Task InterruptFirstDownloadAsync(
        string? eTag = ETag,
        DateTimeOffset? lastModified = null
    )
    {
        using var hc = FakeServer.Respond(_ =>
            Response(
                HttpStatusCode.OK,
                new FailingStream(Content[..5]),
                Content.Length,
                eTag,
                lastModified
            )
        );
        await Assert.ThrowsAsync<DownloadFileFastException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true)
        );
    }

    [Fact]
    public async Task Interrupted_download_continues_when_the_file_is_unchanged()
    {
        await InterruptFirstDownloadAsync();
        Assert.Equal(5, new FileInfo($"{Destination}.part").Length);
        Assert.True(File.Exists($"{Destination}.part.validator"));
        HttpRequestMessage? sent = null;
        using var hc = FakeServer.Respond(request =>
        {
            sent = request;
            return Response(
                HttpStatusCode.PartialContent,
                new MemoryStream(Content[5..]),
                Content.Length - 5,
                ETag,
                range: (5, Content.Length - 1, Content.Length)
            );
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true);

        Assert.Equal(5, sent!.Headers.Range!.Ranges.Single().From);
        Assert.Equal(ETag, sent.Headers.IfRange!.EntityTag!.Tag);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
        Assert.False(File.Exists($"{Destination}.part"));
        Assert.False(File.Exists($"{Destination}.part.validator"));
    }

    [Fact]
    public async Task Interrupted_download_continues_by_last_modified_without_an_etag()
    {
        var lastModified = new DateTimeOffset(2026, 10, 29, 10, 18, 21, TimeSpan.Zero);
        await InterruptFirstDownloadAsync(eTag: null, lastModified: lastModified);
        using var hc = FakeServer.Respond(_ =>
            Response(
                HttpStatusCode.PartialContent,
                new MemoryStream(Content[5..]),
                Content.Length - 5,
                eTag: null,
                lastModified,
                range: (5, Content.Length - 1, Content.Length)
            )
        );

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true);

        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Cancelled_download_keeps_its_partial_file_to_continue()
    {
        var stream = new StallingStream(Content[..5]);
        using var hc = FakeServer.Respond(_ =>
            Response(HttpStatusCode.OK, stream, Content.Length, ETag)
        );
        using var cts = new CancellationTokenSource();

        var download = DownloadFileFast.DownloadAsync(
            hc,
            Url,
            Destination,
            cancellationToken: cts.Token,
            resumeIfUnchanged: true
        );
        // cancel once the 5 bytes are written, not after a fixed delay, which a slow machine
        // can reach before the download has written anything
        await stream.Stalled.WaitAsync(TimeSpan.FromSeconds(30));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

        Assert.Equal(5, new FileInfo($"{Destination}.part").Length);
        Assert.True(File.Exists($"{Destination}.part.validator"));
    }

    [Fact]
    public async Task Changed_file_starts_over_when_the_server_ignores_if_range()
    {
        await InterruptFirstDownloadAsync();
        var changed = Encoding.UTF8.GetBytes("a newer version of the file");
        List<HttpRequestMessage> sent = [];
        using var hc = FakeServer.Respond(request =>
        {
            sent.Add(request);
            // the rest of the new version, as if it were the same file
            return request.Headers.Range is not null
                ? Response(
                    HttpStatusCode.PartialContent,
                    new MemoryStream(changed[5..]),
                    changed.Length - 5,
                    "\"v2\"",
                    range: (5, changed.Length - 1, changed.Length)
                )
                : Response(HttpStatusCode.OK, new MemoryStream(changed), changed.Length, "\"v2\"");
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true);

        Assert.Equal(2, sent.Count);
        Assert.Null(sent[1].Headers.Range);
        Assert.Equal(changed, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Changed_file_sent_whole_by_the_server_replaces_the_partial_file()
    {
        await InterruptFirstDownloadAsync();
        var changed = Encoding.UTF8.GetBytes("a newer version of the file");
        using var hc = FakeServer.Respond(_ =>
            Response(HttpStatusCode.OK, new MemoryStream(changed), changed.Length, "\"v2\"")
        );

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true);

        Assert.Equal(changed, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Range_that_starts_elsewhere_starts_over()
    {
        await InterruptFirstDownloadAsync();
        List<HttpRequestMessage> sent = [];
        using var hc = FakeServer.Respond(request =>
        {
            sent.Add(request);
            return request.Headers.Range is not null
                ? Response(
                    HttpStatusCode.PartialContent,
                    new MemoryStream(Content[3..]),
                    Content.Length - 3,
                    ETag,
                    range: (3, Content.Length - 1, Content.Length)
                )
                : Response(HttpStatusCode.OK, new MemoryStream(Content), Content.Length, ETag);
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true);

        Assert.Equal(2, sent.Count);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Range_not_satisfiable_starts_over()
    {
        await InterruptFirstDownloadAsync();
        List<HttpRequestMessage> sent = [];
        using var hc = FakeServer.Respond(request =>
        {
            sent.Add(request);
            return request.Headers.Range is not null
                ? new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
                : Response(HttpStatusCode.OK, new MemoryStream(Content), Content.Length, ETag);
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true);

        Assert.Equal(2, sent.Count);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Partial_file_without_a_validator_starts_over()
    {
        // the server sent neither an ETag nor a Last-Modified
        await InterruptFirstDownloadAsync(eTag: null);
        HttpRequestMessage? sent = null;
        using var hc = FakeServer.Respond(request =>
        {
            sent = request;
            return Response(HttpStatusCode.OK, new MemoryStream(Content), Content.Length, ETag);
        });

        await DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true);

        Assert.Null(sent!.Headers.Range);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Server_error_keeps_the_partial_file()
    {
        await InterruptFirstDownloadAsync();
        using var hc = FakeServer.Respond(_ => new HttpResponseMessage(
            HttpStatusCode.ServiceUnavailable
        ));

        await Assert.ThrowsAsync<DownloadFileFastException>(() =>
            DownloadFileFast.DownloadAsync(hc, Url, Destination, resumeIfUnchanged: true)
        );

        Assert.Equal(5, new FileInfo($"{Destination}.part").Length);
        Assert.True(File.Exists($"{Destination}.part.validator"));
    }

    private static HttpResponseMessage Response(
        HttpStatusCode status,
        Stream content,
        long length,
        string? eTag,
        DateTimeOffset? lastModified = null,
        (long From, long To, long Total)? range = null
    )
    {
        var body = new StreamContent(content);
        body.Headers.ContentLength = length;
        body.Headers.LastModified = lastModified;
        if (range is { } r)
        {
            body.Headers.ContentRange = new ContentRangeHeaderValue(r.From, r.To, r.Total);
        }
        var response = new HttpResponseMessage(status) { Content = body };
        if (eTag is not null)
        {
            response.Headers.ETag = new EntityTagHeaderValue(eTag);
        }
        return response;
    }

    private static class FakeServer
    {
        public static HttpClient Respond(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
            new(new Handler(respond));

        public static HttpResponseMessage Ok(byte[] content) =>
            Ok(new MemoryStream(content), content.Length);

        public static HttpResponseMessage Ok(Stream content, long? length)
        {
            var body = new StreamContent(content);
            body.Headers.ContentLength = length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
        }

        private class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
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
    }

    /// <summary>
    /// Returns some bytes, then waits for data that never comes, like a connection that died
    /// without being closed
    /// </summary>
    private class StallingStream(byte[] before) : MemoryStream(before)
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
            var read = base.Read(buffer.Span);
            if (read > 0)
            {
                return read;
            }
            _stalled.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    /// <summary>
    /// Returns some bytes, then fails like a dropped connection
    /// </summary>
    private class FailingStream(byte[] before) : MemoryStream(before)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            return read > 0 ? read : throw new IOException("Connection reset");
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            var read = base.Read(buffer.Span);
            return read > 0
                ? ValueTask.FromResult(read)
                : ValueTask.FromException<int>(new IOException("Connection reset"));
        }
    }
}
