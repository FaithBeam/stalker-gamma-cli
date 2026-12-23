using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace Stalker.Gamma.AnomalyEngines;

/// <param name="Installed">The release whose exes are in the Anomaly folder, or null when none of them is</param>
/// <param name="Closest">When none of them is, the one with the most of the exes, or null when none has any</param>
/// <param name="Failed">The archives that couldn't be checked, and why</param>
public sealed record AnomalyEngineIdentifyResult(
    InstalledAnomalyEngine? Installed,
    AnomalyEnginePartialMatch? Closest,
    IReadOnlyList<(AnomalyEngineRelease Archive, string Error)> Failed
);

/// <summary>
/// A release that only some of the installed exes are from, as GAMMA mixes exes of different builds
/// </summary>
/// <param name="Same">The names of the installed exes that are the release's</param>
/// <param name="Different">The names of the ones that aren't, though the release has an exe of that name</param>
public sealed record AnomalyEnginePartialMatch(
    AnomalyEngineRelease Archive,
    IReadOnlyList<string> Same,
    IReadOnlyList<string> Different
);

/// <summary>
/// Finds which release the exes in the Anomaly folder are from, for an engine that wasn't
/// installed by <see cref="AnomalyEngineInstaller"/>, e.g. the one GAMMA comes with
/// </summary>
public class AnomalyEngineIdentifier(
    IHttpClientFactory hcf,
    AnomalyEngineInstaller installer,
    ArchiveService archiveService
)
{
    /// <summary>
    /// How much of a zip's end is downloaded. Its list of files is there, about 100 bytes for each.
    /// </summary>
    private const int ZipTailSize = 1024 * 1024;

    private sealed record ArchiveExe(string Name, long Size, uint Crc32);

    /// <summary>
    /// Compares the exes in the Anomaly folder's bin folder with those in the releases' archives, in
    /// order. Only the end of a zip is downloaded, which lists its files' sizes and CRC-32s. Other
    /// archives are downloaded whole, so they're checked after the zips.
    /// </summary>
    /// <param name="cacheDir">Where archives that have to be downloaded whole go. Ones that don't match aren't kept.</param>
    public async Task<AnomalyEngineIdentifyResult> IdentifyAsync(
        IEnumerable<AnomalyEngineVersion> versions,
        string anomalyDir,
        string cacheDir,
        CancellationToken cancellationToken = default
    )
    {
        var failed = new List<(AnomalyEngineRelease, string)>();
        var exes = Directory
            .EnumerateFiles(Path.Join(anomalyDir, "bin"))
            .Where(IsExe)
            .ToDictionary(x => Path.GetFileName(x), StringComparer.OrdinalIgnoreCase);
        if (exes.Count == 0)
        {
            return new AnomalyEngineIdentifyResult(null, null, failed);
        }

        AnomalyEnginePartialMatch? closest = null;
        var crcs = new Dictionary<string, uint>();
        foreach (var archive in versions.SelectMany(x => x.Archives).OrderBy(x => !IsZip(x)))
        {
            AnomalyEnginePartialMatch match;
            try
            {
                match =
                    IsZip(archive)
                    && await ReadZipExesAsync(archive, cancellationToken) is { } listed
                        ? await MatchAsync(archive, listed)
                        : await DownloadAndMatchAsync(archive);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                failed.Add((archive, e.Message));
                continue;
            }
            if (IsInstalled(match))
            {
                return new AnomalyEngineIdentifyResult(
                    await InstalledAnomalyEngine.CreateAsync(
                        archive,
                        null,
                        match.Same.Select(x => (exes[x], $"bin/{x}")),
                        cancellationToken
                    ),
                    null,
                    failed
                );
            }
            // the newest of equally close ones
            if (match.Same.Count > (closest?.Same.Count ?? 0))
            {
                closest = match;
            }
        }
        return new AnomalyEngineIdentifyResult(null, closest, failed);

        // Exes that were deleted since don't matter, but every one that's there has to be the same
        static bool IsInstalled(AnomalyEnginePartialMatch match) =>
            match is { Same.Count: > 0, Different.Count: 0 };

        async Task<AnomalyEnginePartialMatch> MatchAsync(
            AnomalyEngineRelease archive,
            List<ArchiveExe> archiveExes
        )
        {
            var same = new List<string>();
            var different = new List<string>();
            foreach (var exe in archiveExes)
            {
                if (exes.TryGetValue(exe.Name, out var path))
                {
                    (await IsSameAsync(path, exe) ? same : different).Add(Path.GetFileName(path));
                }
            }
            return new AnomalyEnginePartialMatch(archive, same, different);
        }

        async Task<bool> IsSameAsync(string path, ArchiveExe exe)
        {
            // sizes first, since they rule out most releases without reading the exes
            if (new FileInfo(path).Length != exe.Size)
            {
                return false;
            }
            if (!crcs.TryGetValue(path, out var crc))
            {
                crcs[path] = crc = await Crc32.HashFileAsync(path, cancellationToken);
            }
            return crc == exe.Crc32;
        }

        async Task<AnomalyEnginePartialMatch> DownloadAndMatchAsync(AnomalyEngineRelease archive)
        {
            var archivePath = AnomalyEngineInstaller.GetArchivePath(cacheDir, archive);
            var wasCached = File.Exists(archivePath);
            var extracted = $"{archivePath}.identifying";
            AnomalyEnginePartialMatch? match = null;
            try
            {
                await installer.DownloadAsync(archive, cacheDir, cancellationToken);
                DeleteDirectory(extracted);
                await archiveService.ExtractAsync(
                    archivePath,
                    extracted,
                    _ => { },
                    cancellationToken
                );
                var archiveExes = new List<ArchiveExe>();
                foreach (
                    var exe in Directory
                        .EnumerateFiles(extracted, "*", SearchOption.AllDirectories)
                        .Where(IsExe)
                )
                {
                    archiveExes.Add(
                        new ArchiveExe(
                            Path.GetFileName(exe),
                            new FileInfo(exe).Length,
                            await Crc32.HashFileAsync(exe, cancellationToken)
                        )
                    );
                }
                return match = await MatchAsync(archive, archiveExes);
            }
            finally
            {
                DeleteDirectory(extracted);
                if (!wasCached && (match is null || !IsInstalled(match)))
                {
                    File.Delete(archivePath);
                    // the release's folder, unless another of its archives is cached
                    var releaseDir = Path.GetDirectoryName(archivePath)!;
                    if (!Directory.EnumerateFileSystemEntries(releaseDir).Any())
                    {
                        Directory.Delete(releaseDir);
                    }
                }
            }
        }
    }

    /// <returns>The zip's exes, or null when its list of files can't be read from its end</returns>
    private async Task<List<ArchiveExe>?> ReadZipExesAsync(
        AnomalyEngineRelease archive,
        CancellationToken cancellationToken
    )
    {
        if (archive.Size <= 0)
        {
            return null;
        }
        var start = Math.Max(0, archive.Size - ZipTailSize);
        using var request = new HttpRequestMessage(HttpMethod.Get, archive.Url);
        request.Headers.Range = new RangeHeaderValue(start, archive.Size - 1);
        using var response = await hcf.CreateClient("dlAddon")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            return null;
        }
        var tail = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (tail.Length != archive.Size - start)
        {
            return null;
        }

        try
        {
            using var zip = new ZipArchive(new TailStream(tail, start), ZipArchiveMode.Read);
            return zip
                // zips made on Windows can have backslashes
                .Entries.Select(x => new ArchiveExe(
                    x.FullName[(x.FullName.LastIndexOfAny(['/', '\\']) + 1)..],
                    x.Length,
                    x.Crc32
                ))
                .Where(x => IsExe(x.Name))
                .ToList();
        }
        // e.g. the list is longer than the tail
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static bool IsExe(string path) =>
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsZip(AnomalyEngineRelease archive) =>
        archive.AssetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static void DeleteDirectory(string dir)
    {
        if (Directory.Exists(dir))
        {
            DirUtils.NormalizePermissions(dir);
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// A file of which only the end was downloaded. Reading before it fails.
    /// </summary>
    private sealed class TailStream(byte[] tail, long start) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => start + tail.Length;
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position < start)
            {
                throw new IOException("This part of the file wasn't downloaded");
            }
            var read = (int)Math.Clamp(Length - Position, 0, count);
            Array.Copy(tail, Position - start, buffer, offset, read);
            Position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => Position + offset,
                _ => Length + offset,
            };

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
