namespace Stalker.Gamma.Utilities;

public static class DiskSpace
{
    /// <summary>
    /// Fails before something is written that wouldn't fit, instead of partway through. Does
    /// nothing when the free space can't be found out, e.g. on a network share.
    /// </summary>
    /// <param name="path">Where it's written. It doesn't have to exist yet.</param>
    /// <param name="bytesNeeded">How many more bytes it needs</param>
    /// <param name="purpose">What needs the space, e.g. "the Anomaly download"</param>
    /// <exception cref="NotEnoughDiskSpaceException">There isn't enough free space</exception>
    public static void Ensure(string path, long bytesNeeded, string purpose)
    {
        if (bytesNeeded <= 0 || GetFreeBytes(path) is not { } free || free >= bytesNeeded)
        {
            return;
        }
        throw new NotEnoughDiskSpaceException(
            $"Not enough free space for {purpose} in {path}: {ToGb(bytesNeeded)} needed, {ToGb(free)} free"
        );
    }

    /// <returns>The free bytes on the drive <paramref name="path"/> is on, or null when it can't be found out</returns>
    public static long? GetFreeBytes(string path)
    {
        try
        {
            var dir = Path.GetFullPath(path);
            // DriveInfo needs a folder that exists, and on unix takes any folder on the drive
            while (!Directory.Exists(dir) && Path.GetDirectoryName(dir) is { } parent)
            {
                dir = parent;
            }
            return new DriveInfo(
                OperatingSystem.IsWindows() ? Path.GetPathRoot(dir)! : dir
            ).AvailableFreeSpace;
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string ToGb(long bytes) => $"{bytes / 1e9:F1} GB";
}

public class NotEnoughDiskSpaceException(string message) : IOException(message);
