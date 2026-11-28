using System.Collections.Frozen;
using System.Security.Cryptography;
using Stalker.Gamma.Utilities;

namespace stalker_gamma_cli.Utilities;

/// <summary>
/// Checks Anomaly's files against the MD5s it ships in tools/checksums.md5
/// </summary>
public static class AnomalyChecksumUtility
{
    /// <summary>
    /// How many files are hashed at once. MD5 is the bottleneck on an SSD, so this keeps every
    /// core busy: limiting it to 2 made checking 16 GB on an NVMe drive 5x slower.
    /// </summary>
    private static readonly int Parallelism = Environment.ProcessorCount;

    /// <summary>
    /// Files the game edits when it runs, keyed by their path inside the Anomaly folder with /
    /// separators. They can't be told apart from corrupt ones, so a mismatch isn't a failure.
    /// </summary>
    private static readonly FrozenSet<string> GameEditedFiles = new[]
    {
        // e.g. the $mcmlogs$ folder is added to it
        "fsgame.ltx",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <param name="Md5">The expected MD5 in lowercase hex</param>
    /// <param name="RelativePath">The path inside the Anomaly folder, with this OS's separators</param>
    /// <param name="FullPath">The path on disk</param>
    public sealed record Checksum(string Md5, string RelativePath, string FullPath);

    /// <param name="Error">Why the file couldn't be read when <paramref name="Status"/> is <see cref="ChecksumStatus.Unreadable"/></param>
    public sealed record Result(Checksum Checksum, ChecksumStatus Status, string? Error = null);

    /// <param name="Checksums">The checksums in the order they're listed</param>
    /// <param name="InvalidLines">The 1-based numbers of lines that aren't a checksum</param>
    public sealed record ParseResult(List<Checksum> Checksums, List<int> InvalidLines);

    public static string GetChecksumsPath(string anomalyPath) =>
        Path.Join(anomalyPath, "tools", "checksums.md5");

    public static async Task<ParseResult> ParseAsync(
        string anomalyPath,
        string checksumsPath,
        CancellationToken cancellationToken = default
    ) => Parse(anomalyPath, await File.ReadAllLinesAsync(checksumsPath, cancellationToken));

    /// <summary>
    /// Parses md5sum lines, "&lt;md5&gt; *&lt;path&gt;" in binary mode or "&lt;md5&gt;  &lt;path&gt;"
    /// in text mode, with \ or / separators. Blank lines are ignored.
    /// </summary>
    public static ParseResult Parse(string anomalyPath, IEnumerable<string> lines)
    {
        var checksums = new List<Checksum>();
        var invalidLines = new List<int>();
        var lineNumber = 0;
        foreach (var rawLine in lines)
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var space = line.IndexOfAny([' ', '\t']);
            var path = space < 0 ? "" : line[(space + 1)..].TrimStart();
            if (path.StartsWith('*'))
            {
                path = path[1..];
            }
            path = path.Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);
            var md5 = space < 0 ? line : line[..space];
            if (md5.Length != 32 || !md5.All(char.IsAsciiHexDigit) || path.Length == 0)
            {
                invalidLines.Add(lineNumber);
                continue;
            }

            checksums.Add(
                new Checksum(
                    md5.ToLowerInvariant(),
                    path,
                    Path.GetFullPath(Path.Join(anomalyPath, path))
                )
            );
        }
        return new ParseResult(checksums, invalidLines);
    }

    /// <summary>
    /// Hashes the files one per core at a time, starting in the order they're listed, so awaiting the
    /// results in order gives each one about as soon as it's ready.
    /// </summary>
    /// <param name="checksums"></param>
    /// <param name="gammaPatches">
    /// The git blob ids of the files GAMMA replaces Anomaly's with, keyed by their path inside the
    /// Anomaly folder with / separators. A file that matches one is
    /// <see cref="ChecksumStatus.ChangedByGamma"/> instead of corrupt.
    /// </param>
    /// <param name="cancellationToken"></param>
    /// <returns>A task for each checksum, in the same order</returns>
    public static List<Task<Result>> Check(
        IReadOnlyList<Checksum> checksums,
        IReadOnlyDictionary<string, string>? gammaPatches = null,
        CancellationToken cancellationToken = default
    )
    {
        // SemaphoreSlim releases waiters in the order they started waiting
        var throttle = new SemaphoreSlim(Parallelism);
        return checksums
            .Select(x => CheckAsync(x, gammaPatches, throttle, cancellationToken))
            .ToList();
    }

    private static async Task<Result> CheckAsync(
        Checksum checksum,
        IReadOnlyDictionary<string, string>? gammaPatches,
        SemaphoreSlim throttle,
        CancellationToken cancellationToken
    )
    {
        await throttle.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(checksum.FullPath))
            {
                return new Result(checksum, ChecksumStatus.NotFound);
            }

            var md5 = await HashUtils.HashFile(
                checksum.FullPath,
                HashAlgorithmName.MD5,
                cancellationToken: cancellationToken
            );
            if (string.Equals(md5, checksum.Md5, StringComparison.OrdinalIgnoreCase))
            {
                return new Result(checksum, ChecksumStatus.Ok);
            }

            var relativePath = checksum.RelativePath.Replace(Path.DirectorySeparatorChar, '/');
            // GAMMA's files are in git, which identifies them by their blob id instead of an MD5
            var changedByGamma =
                gammaPatches?.TryGetValue(relativePath, out var blobId) == true
                && string.Equals(
                    await HashUtils.GitBlobIdAsync(checksum.FullPath, cancellationToken),
                    blobId,
                    StringComparison.OrdinalIgnoreCase
                );
            return new Result(
                checksum,
                changedByGamma ? ChecksumStatus.ChangedByGamma
                    : GameEditedFiles.Contains(relativePath) ? ChecksumStatus.ChangedByGame
                    : ChecksumStatus.Corrupt
            );
        }
        // e.g. the running game has it open, or it isn't readable by this user
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Result(checksum, ChecksumStatus.Unreadable, e.Message);
        }
        finally
        {
            throttle.Release();
        }
    }
}
