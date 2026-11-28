using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Stalker.Gamma.Utilities;

public static class DownloadFileFast
{
    /// <param name="resume">
    /// Continue an existing partial file at <paramref name="downloadPath"/>. Otherwise the file
    /// is downloaded next to it and only moved to <paramref name="downloadPath"/> once complete,
    /// so an interrupted download never leaves a truncated archive that looks finished.
    /// </param>
    /// <param name="expectedMd5">
    /// The archive's MD5, which is checked as it downloads. A mismatch throws
    /// <see cref="DownloadFileFastMd5MismatchException"/> and nothing is left behind. Since a bad
    /// file can't pass for a good one, an interrupted download keeps its partial file next to
    /// <paramref name="downloadPath"/> and the next call continues it instead of starting over.
    /// </param>
    /// <param name="stallTimeout">
    /// How long the download may go without receiving any data before it fails, so a connection
    /// that died without being closed fails like any other error instead of hanging forever.
    /// Defaults to <see cref="DefaultStallTimeout"/>.
    /// </param>
    /// <param name="resumeIfUnchanged">
    /// Without <paramref name="expectedMd5"/>, keep the partial file of an interrupted download and
    /// continue it next time, as long as the server's ETag or Last-Modified shows it's still the
    /// same file. They're saved next to the partial file, and checked on the server's response
    /// itself since some servers ignore If-Range. A changed or unknown file starts over.
    /// </param>
    public static async Task DownloadAsync(
        HttpClient hc,
        string url,
        string downloadPath,
        Action<DownloadProgress>? onProgress = null,
        CancellationToken cancellationToken = default,
        bool resume = false,
        string? expectedMd5 = null,
        TimeSpan? stallTimeout = null,
        bool resumeIfUnchanged = false
    )
    {
        var readTimeout = stallTimeout ?? DefaultStallTimeout;
        if (resume)
        {
            var md5 = await DownloadToAsync(
                hc,
                url,
                downloadPath,
                onProgress,
                resume,
                computeMd5: expectedMd5 is not null,
                readTimeout,
                validatorPath: null,
                cancellationToken
            );
            ThrowIfMd5Mismatch(url, downloadPath, expectedMd5, md5);
            return;
        }

        // without a hash a partial file from an older version of the archive can't be told apart
        // from one of this version, so it's only continued when the hash or the server's
        // validator can catch it
        var partialPath = GetPartialPath(downloadPath);
        var validatorPath =
            resumeIfUnchanged && expectedMd5 is null ? GetValidatorPath(downloadPath) : null;
        var resumePartial = expectedMd5 is not null || validatorPath is not null;
        try
        {
            var md5 = await DownloadToAsync(
                hc,
                url,
                partialPath,
                onProgress,
                resumePartial,
                computeMd5: expectedMd5 is not null,
                readTimeout,
                validatorPath,
                cancellationToken
            );
            ThrowIfMd5Mismatch(url, partialPath, expectedMd5, md5);
            File.Move(partialPath, downloadPath, overwrite: true);
            if (validatorPath is not null)
            {
                TryDelete(validatorPath);
            }
        }
        catch (Exception e) when (!resumePartial || e is DownloadFileFastMd5MismatchException)
        {
            DeletePartial(downloadPath);
            throw;
        }
    }

    /// <summary>
    /// Deletes what an interrupted download of <paramref name="downloadPath"/> kept to continue
    /// from, e.g. when the file is no longer needed
    /// </summary>
    public static void DeletePartial(string downloadPath)
    {
        TryDelete(GetPartialPath(downloadPath));
        TryDelete(GetValidatorPath(downloadPath));
    }

    private static string GetPartialPath(string downloadPath) => $"{downloadPath}.part";

    private static string GetValidatorPath(string downloadPath) =>
        $"{GetPartialPath(downloadPath)}.validator";

    /// <summary>
    /// Matches the stall timeout of the requests made with curl
    /// </summary>
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(60);

    private static void ThrowIfMd5Mismatch(
        string url,
        string path,
        string? expectedMd5,
        string? actualMd5
    )
    {
        if (
            expectedMd5 is null
            || string.Equals(expectedMd5, actualMd5, StringComparison.OrdinalIgnoreCase)
        )
        {
            return;
        }

        TryDelete(path);
        throw new DownloadFileFastMd5MismatchException(
            $"""
            Downloaded file doesn't match its MD5
            Url: {url}
            Download Path: {path}
            Expected MD5: {expectedMd5}
            Actual MD5: {actualMd5}
            """
        );
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <returns>The file's lowercase hex MD5 when <paramref name="computeMd5"/>, else null</returns>
    private static async Task<string?> DownloadToAsync(
        HttpClient hc,
        string url,
        string downloadPath,
        Action<DownloadProgress>? onProgress,
        bool resume,
        bool computeMd5,
        TimeSpan readTimeout,
        string? validatorPath,
        CancellationToken cancellationToken
    )
    {
        const int bufferSize = 1024 * 1024;

        try
        {
            var existingBytes =
                resume && File.Exists(downloadPath) ? new FileInfo(downloadPath).Length : 0;
            var savedValidator = validatorPath is null ? null : HttpValidator.Read(validatorPath);
            // without the validator there's no telling which file the partial file is from
            if (validatorPath is not null && savedValidator is null)
            {
                existingBytes = 0;
            }

            var firstResponse = await SendAsync(
                hc,
                url,
                existingBytes,
                savedValidator,
                cancellationToken
            );
            // a 206 must continue the same file where the partial file ends, or the bytes would be
            // appended to a different file. A 416 can't show it's the same file either, since the
            // partial file may be a whole older version. A 200 is the whole current file, and an
            // error fails as usual, keeping the partial file
            if (
                savedValidator is not null
                && existingBytes > 0
                && firstResponse.StatusCode
                    is HttpStatusCode.PartialContent
                        or HttpStatusCode.RequestedRangeNotSatisfiable
                && !savedValidator.Continues(firstResponse, existingBytes)
            )
            {
                firstResponse.Dispose();
                existingBytes = 0;
                firstResponse = await SendAsync(hc, url, 0, null, cancellationToken);
            }
            using var response = firstResponse;

            // nothing exists past the bytes already downloaded, so the file is complete
            if (
                existingBytes > 0
                && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable
            )
            {
                onProgress?.Invoke(new DownloadProgress(existingBytes, existingBytes));
                return computeMd5
                    ? await HashUtils.HashFile(
                        downloadPath,
                        HashAlgorithmName.MD5,
                        cancellationToken: cancellationToken
                    )
                    : null;
            }
            response.EnsureSuccessStatusCode();

            // a server that ignores the range sends the whole file with 200 instead of 206
            var append = response.StatusCode == HttpStatusCode.PartialContent;
            var offset = append ? existingBytes : 0;

            // saved before the file so the partial file is never kept without the validator that
            // tells which file it's from
            if (validatorPath is not null && !append)
            {
                if (HttpValidator.From(response) is { } validator)
                {
                    validator.Write(validatorPath);
                }
                else
                {
                    TryDelete(validatorPath);
                }
            }

            using var md5 = computeMd5 ? IncrementalHash.CreateHash(HashAlgorithmName.MD5) : null;
            if (md5 is not null && append)
            {
                await AppendFileToHashAsync(md5, downloadPath, cancellationToken);
            }

            // null when the server doesn't send Content-Length, e.g. github archive zips which are
            // generated on the fly and streamed with chunked transfer encoding
            var totalBytes = response.Content.Headers.ContentLength + offset;

            await using var fs = new FileStream(
                downloadPath,
                append ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: bufferSize
            );
            await using var contentStream = await response.Content.ReadAsStreamAsync(
                cancellationToken
            );

            long bytesRead = offset;
            await StreamChunkFast.ChunkAsync(
                contentStream,
                chunkFunc: async args =>
                {
                    await fs.WriteAsync(args.Buffer.AsMemory(0, args.BytesRead), cancellationToken);
                    md5?.AppendData(args.Buffer, 0, args.BytesRead);
                    bytesRead = offset + args.TotalBytesRead;
                    onProgress?.Invoke(new DownloadProgress(bytesRead, totalBytes));
                },
                cancellationToken: cancellationToken,
                readTimeout: readTimeout
            );

            // The size is known once the download finishes, so always report completion
            onProgress?.Invoke(new DownloadProgress(bytesRead, bytesRead));
            return md5 is null ? null : Convert.ToHexStringLower(md5.GetHashAndReset());
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DownloadFileFastException(
                $"""
                Error downloading file
                Url: {url}
                Download Path: {downloadPath}
                Exception Message: {e.Message}
                """,
                e
            );
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient hc,
        string url,
        long existingBytes,
        HttpValidator? validator,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existingBytes > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existingBytes, null);
            // a server that honors it sends the whole file when it changed
            request.Headers.IfRange = validator?.IfRange;
        }
        return await hc.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );
    }

    /// <summary>
    /// Identifies which version of a file the server sent: its strong ETag, or else its
    /// Last-Modified. A weak ETag doesn't promise the same bytes, so it isn't used.
    /// </summary>
    private sealed record HttpValidator(string? ETag, DateTimeOffset? LastModified)
    {
        private const string ETagPrefix = "ETag: ";
        private const string LastModifiedPrefix = "Last-Modified: ";

        public static HttpValidator? From(HttpResponseMessage response)
        {
            var eTag = response.Headers.ETag is { IsWeak: false } tag ? tag.Tag : null;
            var lastModified = response.Content.Headers.LastModified;
            return eTag is null && lastModified is null ? null : new(eTag, lastModified);
        }

        public RangeConditionHeaderValue IfRange =>
            ETag is not null
                ? new RangeConditionHeaderValue(new EntityTagHeaderValue(ETag))
                : new RangeConditionHeaderValue(LastModified!.Value);

        /// <summary>
        /// Whether a response is the rest of this file, starting where the partial file ends
        /// </summary>
        public bool Continues(HttpResponseMessage response, long existingBytes) =>
            response.StatusCode == HttpStatusCode.PartialContent
            && response.Content.Headers.ContentRange?.From == existingBytes
            && From(response) is { } current
            && (
                ETag is not null
                    ? current.ETag == ETag
                    : current.LastModified is not null && current.LastModified == LastModified
            );

        public void Write(string path) =>
            File.WriteAllLines(
                path,
                [
                    .. ETag is null ? Array.Empty<string>() : [ETagPrefix + ETag],
                    .. LastModified is null
                        ? Array.Empty<string>()
                        : [LastModifiedPrefix + LastModified.Value.ToString("R")],
                ]
            );

        /// <returns>The saved validator, or null if there's none or it can't be read</returns>
        public static HttpValidator? Read(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                string? eTag = null;
                DateTimeOffset? lastModified = null;
                foreach (var line in File.ReadAllLines(path))
                {
                    if (line.StartsWith(ETagPrefix, StringComparison.Ordinal))
                    {
                        eTag = line[ETagPrefix.Length..];
                    }
                    else if (
                        line.StartsWith(LastModifiedPrefix, StringComparison.Ordinal)
                        && DateTimeOffset.TryParse(
                            line[LastModifiedPrefix.Length..],
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeUniversal,
                            out var parsed
                        )
                    )
                    {
                        lastModified = parsed;
                    }
                }
                return eTag is null && lastModified is null ? null : new(eTag, lastModified);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private static async Task AppendFileToHashAsync(
        IncrementalHash hash,
        string path,
        CancellationToken cancellationToken
    )
    {
        await using var fs = File.OpenRead(path);
        await StreamChunkFast.ChunkAsync(
            fs,
            chunkFunc: args =>
            {
                hash.AppendData(args.Buffer, 0, args.BytesRead);
                return Task.CompletedTask;
            },
            cancellationToken: cancellationToken
        );
    }
}

/// <summary>
/// Progress of a download.
/// </summary>
/// <param name="BytesRead">Bytes downloaded so far</param>
/// <param name="TotalBytes">Total size of the download, or null if the server didn't report it</param>
public readonly record struct DownloadProgress(long BytesRead, long? TotalBytes)
{
    /// <summary>
    /// Fraction downloaded from 0 to 1, or null if the total size is unknown.
    /// </summary>
    public double? Percent => TotalBytes > 0 ? (double)BytesRead / TotalBytes.Value : null;
}

public class DownloadFileFastException : Exception
{
    public DownloadFileFastException(string msg)
        : base(msg) { }

    public DownloadFileFastException(string msg, Exception innerException)
        : base(msg, innerException) { }
}

/// <summary>
/// A download finished, but its MD5 isn't the one expected, e.g. a mirror served a corrupt or
/// different file
/// </summary>
public class DownloadFileFastMd5MismatchException(string msg) : DownloadFileFastException(msg);
