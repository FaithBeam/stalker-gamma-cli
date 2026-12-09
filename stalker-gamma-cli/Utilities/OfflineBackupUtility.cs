using System.Formats.Tar;
using System.Text.RegularExpressions;
using Stalker.Gamma.GammaInstallerServices.SpecialRepos;
using Stalker.Gamma.Services;
using Stalker.Gamma.Utilities;

namespace stalker_gamma_cli.Utilities;

/// <summary>
/// Creates an offline backup: a tar archive of the cache folder plus the MO2 profile's
/// modpack_maker_list.txt and modlist.txt, laid out like the Create Offline Install wiki page's
/// <c>tar -cvf archive.tar ./cache/ -C ./gamma/profiles/G.A.M.M.A modlist.txt modpack_maker_list.txt</c>,
/// so <see cref="OfflineArchiveUtility"/> can install it with full-install --offline-archive-path
/// </summary>
public static partial class OfflineBackupUtility
{
    public const string PatchNotesFileName = "Patchnotes.md";
    private const string CacheFolder = "cache";
    private const string PartialExtension = ".partial";

    /// <summary>
    /// The bare Stalker_GAMMA repo in the cache, which an offline install extracts GAMMA from
    /// </summary>
    public static string GetStalkerGammaRepoPath(string cache) =>
        Path.Join(cache, $"{StalkerGammaRepo.RepoName}.git");

    /// <summary>
    /// The GAMMA version in the patch notes of the Stalker_GAMMA commit an offline install of
    /// the cache extracts
    /// </summary>
    /// <returns>The version, e.g. 0.9.5, or null when the patch notes don't have one</returns>
    /// <exception cref="GitUtilityException">The repo couldn't be read</exception>
    public static string? GetGammaVersion(string cache, string branch) =>
        GitService.ReadRootFile(GetStalkerGammaRepoPath(cache), branch, PatchNotesFileName)
            is { } patchNotes
            ? ParseGammaVersion(patchNotes)
            : null;

    /// <summary>
    /// The version in the patch notes' first heading that has one, e.g. 0.9.5 from
    /// <c># **GAMMA 0.9.5**</c> or 0.9.4 from <c># **S.T.A.L.K.E.R. G.A.M.M.A. 0.9.4 Patch Notes**</c>
    /// </summary>
    public static string? ParseGammaVersion(string patchNotes) =>
        patchNotes
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('#'))
            .Select(line => VersionRx().Match(line))
            .FirstOrDefault(match => match.Success)
            ?.Value;

    /// <summary>
    /// The wiki's stalker-gamma-cache.yyyy-MM-dd.tar with the GAMMA version in it, e.g.
    /// stalker-gamma-0.9.5-cache.2026-12-09.tar
    /// </summary>
    public static string GetFileName(string? gammaVersion, DateTime date) =>
        string.IsNullOrWhiteSpace(gammaVersion)
            ? $"stalker-gamma-cache.{date:yyyy-MM-dd}.tar"
            : $"stalker-gamma-{gammaVersion}-cache.{date:yyyy-MM-dd}.tar";

    /// <summary>
    /// Where the backup is written
    /// </summary>
    /// <param name="output">A folder to write <paramref name="fileName"/> to, or the backup's own path. The current folder when empty.</param>
    /// <param name="fileName">From <see cref="GetFileName"/></param>
    public static string ResolveOutputPath(string? output, string fileName)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return Path.GetFullPath(fileName);
        }

        return Directory.Exists(output) || Path.EndsInDirectorySeparator(output)
            ? Path.GetFullPath(Path.Join(output, fileName))
            : Path.GetFullPath(output);
    }

    /// <summary>
    /// Writes the backup to <paramref name="outputPath"/>. It's written next to it with a
    /// .partial extension first, so a failed or cancelled backup never looks finished.
    /// </summary>
    /// <param name="cache">The cache folder, written to the archive as cache/</param>
    /// <param name="modPackMakerList">The MO2 profile's modpack_maker_list.txt</param>
    /// <param name="modList">The MO2 profile's modlist.txt</param>
    /// <param name="outputPath">From <see cref="ResolveOutputPath"/></param>
    /// <param name="progress">Fraction of the bytes written, 0 to 1</param>
    /// <param name="ct"></param>
    /// <exception cref="NotEnoughDiskSpaceException">The backup wouldn't fit</exception>
    public static Task<OfflineBackupResult> CreateAsync(
        string cache,
        string modPackMakerList,
        string modList,
        string outputPath,
        Action<double>? progress,
        CancellationToken ct
    ) => Task.Run(() => Create(cache, modPackMakerList, modList, outputPath, progress, ct), ct);

    private static OfflineBackupResult Create(
        string cache,
        string modPackMakerList,
        string modList,
        string outputPath,
        Action<double>? progress,
        CancellationToken ct
    )
    {
        var cacheRoot = Path.GetFullPath(cache);
        var partialPath = outputPath + PartialExtension;
        // the backup may be written into the cache folder, and mustn't pack itself
        var excluded = new HashSet<string>(PathComparer) { outputPath, partialPath };
        var entries = new DirectoryInfo(cacheRoot)
            .EnumerateFileSystemInfos(
                "*",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    // the defaults skip hidden files, which are dotfiles on Linux and macOS
                    AttributesToSkip = 0,
                }
            )
            .Where(x => !excluded.Contains(x.FullName))
            .Select(x => (Info: x, Name: ToEntryName(cacheRoot, x)))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();
        var lists = new[] { modPackMakerList, modList }.Select(x => new FileInfo(x)).ToList();
        var totalBytes =
            entries.Sum(x => IsRegularFile(x.Info) ? ((FileInfo)x.Info).Length : 0)
            + lists.Sum(x => x.Length);

        DiskSpace.Ensure(
            Path.GetDirectoryName(outputPath)!,
            // a pax header and the padding to 512 bytes is less than 2KB an entry
            totalBytes + (entries.Count + lists.Count + 1) * 2048L,
            "the offline backup"
        );

        long written = 0;
        var done = false;
        // 100% once, though the last file's final reads and finishing all reach it
        void Report(double pct)
        {
            if (done)
            {
                return;
            }
            done = pct >= 1;
            progress?.Invoke(Math.Min(pct, 1));
        }
        void OnRead(int bytes)
        {
            if (bytes == 0)
            {
                return;
            }
            written += bytes;
            Report((double)written / totalBytes);
        }

        try
        {
            using (
                var stream = new FileStream(
                    partialPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 1024 * 1024
                )
            )
            using (var writer = new TarWriter(stream, TarEntryFormat.Pax))
            {
                // written by hand, since the cache folder may be a link to the real one
                writer.WriteEntry(
                    new PaxTarEntry(TarEntryType.Directory, $"{CacheFolder}/")
                    {
                        ModificationTime = Directory.GetLastWriteTimeUtc(cacheRoot),
                        Mode = DirectoryMode,
                    }
                );
                foreach (var (info, name) in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    WriteEntry(writer, info, name, OnRead, ct);
                }
                foreach (var list in lists)
                {
                    WriteEntry(writer, list, list.Name, OnRead, ct);
                }
            }

            File.Move(partialPath, outputPath);
        }
        catch
        {
            File.Delete(partialPath);
            throw;
        }

        Report(1);
        var files = entries.Count(x => IsRegularFile(x.Info)) + lists.Count;
        return new OfflineBackupResult(outputPath, files, totalBytes);
    }

    /// <summary>
    /// Regular files are written with their contents counted for progress. Folders and links
    /// are written as they are.
    /// </summary>
    private static void WriteEntry(
        TarWriter writer,
        FileSystemInfo info,
        string name,
        Action<int> onRead,
        CancellationToken ct
    )
    {
        if (!IsRegularFile(info))
        {
            writer.WriteEntry(info.FullName, info is DirectoryInfo ? $"{name}/" : name);
            return;
        }

        using var data = new CountingReadStream(
            new FileStream(
                info.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1024 * 1024,
                FileOptions.SequentialScan
            ),
            onRead,
            ct
        );
        var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
        {
            // full-install skips extracting cache files whose size and modified time match
            ModificationTime = info.LastWriteTimeUtc,
            DataStream = data,
        };
        if (!OperatingSystem.IsWindows())
        {
            entry.Mode = File.GetUnixFileMode(info.FullName);
        }
        writer.WriteEntry(entry);
    }

    private static bool IsRegularFile(FileSystemInfo info) =>
        info is FileInfo && info.LinkTarget is null;

    private static string ToEntryName(string cacheRoot, FileSystemInfo info) =>
        $"{CacheFolder}/{Path.GetRelativePath(cacheRoot, info.FullName).Replace('\\', '/')}";

    private const UnixFileMode DirectoryMode =
        UnixFileMode.UserRead
        | UnixFileMode.UserWrite
        | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead
        | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead
        | UnixFileMode.OtherExecute;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    [GeneratedRegex(@"(?<![\d.])\d+(?:\.\d+)+[a-z]?(?!\w|\.\d)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRx();

    /// <summary>
    /// Passes reads through to a file, counting the bytes read and stopping when cancelled
    /// </summary>
    private sealed class CountingReadStream(Stream inner, Action<int> onRead, CancellationToken ct)
        : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ct.ThrowIfCancellationRequested();
            var read = inner.Read(buffer);
            onRead(read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

/// <param name="Path">The backup</param>
/// <param name="Files">Number of files in it</param>
/// <param name="Bytes">Size of the files in it</param>
public sealed record OfflineBackupResult(string Path, int Files, long Bytes);
