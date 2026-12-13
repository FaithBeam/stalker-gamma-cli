using System.Collections.Concurrent;
using System.Runtime.Serialization;

namespace Stalker.Gamma.GammaInstallerServices;

public interface IGammaProgress
{
    int TotalMods { get; set; }
    event EventHandler<GammaProgress.GammaInstallProgressEventArgs>? ProgressChanged;
    event EventHandler<GammaProgress.GammaInstallWarningEventArgs>? Warning;
}

public static class GammaProgressExtensions
{
    extension(GammaProgressType e)
    {
        public string GetHumanReadableString() =>
            e switch
            {
                GammaProgressType.Download => "Download",
                GammaProgressType.Extract => "Extract",
                GammaProgressType.Expand => "Expand",
                GammaProgressType.CheckMd5 => "Check MD5",
                GammaProgressType.Skipped => "Skipped",
                GammaProgressType.Archive => "Archive",
                _ => throw new ArgumentOutOfRangeException(nameof(e), e, null),
            };
    }

    extension(GammaProgress.GammaInstallProgressEventArgs e)
    {
        /// <summary>
        /// The progress as a percentage, or the bytes downloaded so far when the total is unknown.
        /// </summary>
        public string GetHumanReadableProgress() =>
            e.Progress is { } pct ? $"{pct:P2}" : FormatBytes(e.BytesDownloaded ?? 0);
    }

    private static string FormatBytes(long bytes) =>
        bytes switch
        {
            >= 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):F2} GB",
            >= 1024 * 1024 => $"{bytes / (1024.0 * 1024):F2} MB",
            >= 1024 => $"{bytes / 1024.0:F2} KB",
            _ => $"{bytes} B",
        };
}

public class GammaProgress : IGammaProgress
{
    private int _completedMods;
    private readonly ConcurrentDictionary<string, GammaInstallProgressEventArgs> _lastProgress =
        new();
    private GammaInstallProgressEventArgs? _latestProgress;

    public int TotalMods { get; set; }

    /// <summary>
    /// Counts a record as complete and raises its last progress event again with the new count.
    /// Its own events are raised before it's counted, so otherwise the count it completes would
    /// only show with the next event, and the last record's never would.
    /// </summary>
    /// <param name="name">The record's name, as its progress events have it. A record that raised
    /// none, e.g. one skipped on resume, raises the latest event of any record again instead.</param>
    internal void IncrementCompletedMods(string name)
    {
        Interlocked.Increment(ref _completedMods);
        if ((_lastProgress.TryGetValue(name, out var last) ? last : _latestProgress) is { } e)
        {
            // a copy, since whoever got the original may change its counts
            OnProgressChanged((GammaInstallProgressEventArgs)e.Copy());
        }
    }

    internal void Reset()
    {
        _completedMods = 0;
        TotalMods = 0;
        _lastProgress.Clear();
        _latestProgress = null;
    }

    public event EventHandler<GammaInstallProgressEventArgs>? ProgressChanged;
    public event EventHandler<GammaInstallWarningEventArgs>? Warning;

    internal void OnWarning(GammaInstallWarningEventArgs e) => Warning?.Invoke(this, e);

    internal void OnProgressChanged(GammaInstallProgressEventArgs e)
    {
        _lastProgress[e.Name] = e;
        _latestProgress = e;
        e.Complete = _completedMods;
        e.Total = TotalMods;
        ProgressChanged?.Invoke(this, e);
    }

    /// <summary>
    /// Something went wrong that the install recovered from or will retry, e.g. an addon that
    /// failed and is retried after the rest of the addons finish.
    /// </summary>
    public class GammaInstallWarningEventArgs : EventArgs
    {
        public required string Message { get; init; }
        public Exception? Exception { get; init; }
    }

    public class GammaInstallProgressEventArgs
        : EventArgs,
            IEquatable<GammaInstallProgressEventArgs>
    {
        public required string Name { get; init; }
        public required GammaProgressType ProgressType { get; init; }

        /// <summary>
        /// Fraction complete from 0 to 1, or null if it can't be known, e.g. a download whose
        /// server didn't report its size. Use <see cref="BytesDownloaded"/> instead in that case.
        /// </summary>
        public required double? Progress { get; init; }

        /// <summary>
        /// Bytes downloaded so far. Only set for downloads.
        /// </summary>
        public long? BytesDownloaded { get; init; }

        /// <summary>
        /// Total size of the download, or null if unknown. Only set for downloads.
        /// </summary>
        public long? TotalBytes { get; init; }
        public required string Url { get; init; }
        public required string ArchiveName { get; init; }
        public required string DownloadPath { get; init; }
        public required string ExtractPath { get; init; }
        public int Complete { get; set; }
        public int Total { get; set; }

        internal object Copy() => MemberwiseClone();

        public bool Equals(GammaInstallProgressEventArgs? other)
        {
            if (other is null)
                return false;
            if (ReferenceEquals(this, other))
                return true;
            return Name == other.Name
                && ProgressType == other.ProgressType
                && Progress.Equals(other.Progress)
                && BytesDownloaded == other.BytesDownloaded
                && TotalBytes == other.TotalBytes
                && Url == other.Url
                && ArchiveName == other.ArchiveName
                && DownloadPath == other.DownloadPath
                && ExtractPath == other.ExtractPath;
        }

        public override bool Equals(object? obj)
        {
            if (obj is null)
                return false;
            if (ReferenceEquals(this, obj))
                return true;
            if (obj.GetType() != GetType())
                return false;
            return Equals((GammaInstallProgressEventArgs)obj);
        }

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Name);
            hash.Add(ProgressType);
            hash.Add(Progress);
            hash.Add(BytesDownloaded);
            hash.Add(TotalBytes);
            hash.Add(Url);
            hash.Add(ArchiveName);
            hash.Add(DownloadPath);
            hash.Add(ExtractPath);
            return hash.ToHashCode();
        }
    }
}

public enum GammaProgressType
{
    Download,
    Extract,
    Expand,
    CheckMd5,
    Skipped,

    /// <summary>
    /// Writing files into an archive, e.g. an offline backup of the cache
    /// </summary>
    Archive,
}
