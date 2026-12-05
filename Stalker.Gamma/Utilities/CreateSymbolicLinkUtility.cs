using Stalker.Gamma.Services;

namespace Stalker.Gamma.Utilities;

public static class CreateSymbolicLinkUtility
{
    /// <summary>
    /// Makes <paramref name="path"/> a symbolic link to the folder <paramref name="pathToTarget"/>.
    /// A link to another folder, or to one that's gone, is replaced. A real folder's contents are
    /// moved into the target first, so what was downloaded there isn't lost or downloaded again.
    /// Nothing is done when the two are the same folder. On Windows the link is only added to
    /// <paramref name="powerShellCmdBuilder"/>, since creating it needs an elevated PowerShell.
    /// </summary>
    /// <exception cref="SymbolicLinkConflictException">
    /// The target is inside the folder, or both have an entry with the same name that isn't the
    /// same file. Entries that could be moved have been.
    /// </exception>
    public static void Create(
        string path,
        string pathToTarget,
        PowerShellCmdBuilder powerShellCmdBuilder
    )
    {
        path = Normalize(path);
        pathToTarget = Normalize(pathToTarget);
        if (SamePath(path, pathToTarget))
        {
            return;
        }

        var dir = new DirectoryInfo(path);
        if (dir.LinkTarget is { } linkTarget)
        {
            if (PointsAt(dir, linkTarget, pathToTarget))
            {
                return;
            }
            // removes the link, never what it points to. DirectoryInfo.Delete refuses a link
            // whose folder is gone, and Windows removes a folder link like an empty folder.
            if (OperatingSystem.IsWindows())
            {
                Directory.Delete(path);
            }
            else
            {
                File.Delete(path);
            }
        }
        else if (dir.Exists)
        {
            MoveContents(path, pathToTarget);
            dir.Delete();
        }

        if (OperatingSystem.IsWindows())
        {
            powerShellCmdBuilder.WithCreateSymbolicLink(path, pathToTarget);
        }
        else
        {
            Directory.CreateSymbolicLink(path, pathToTarget);
        }
    }

    private static bool PointsAt(DirectoryInfo link, string linkTarget, string pathToTarget)
    {
        var target = Normalize(
            Path.GetFullPath(StripDevicePrefix(linkTarget), link.Parent!.FullName)
        );
        if (SamePath(target, pathToTarget))
        {
            return true;
        }
        // the same folder can be spelled two ways, e.g. through another link, and replacing a
        // working link would cost Windows users a UAC prompt on every run
        try
        {
            return link.ResolveLinkTarget(returnFinalTarget: true) is { Exists: true } final
                && SamePath(Normalize(final.FullName), ResolveFinal(pathToTarget));
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string ResolveFinal(string path)
    {
        try
        {
            return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true) is { } final
                ? Normalize(final.FullName)
                : path;
        }
        catch (IOException)
        {
            return path;
        }
    }

    /// <summary>
    /// Moves every entry of <paramref name="sourceDir"/> that <paramref name="destDir"/> doesn't
    /// already have into it, across drives too. Files it already has an identical copy of are
    /// deleted.
    /// </summary>
    private static void MoveContents(string sourceDir, string destDir)
    {
        if (IsInside(destDir, sourceDir))
        {
            throw new SymbolicLinkConflictException(
                $"Can't link {sourceDir} to {destDir}, which is inside it. Use a cache folder outside of {sourceDir}."
            );
        }
        Directory.CreateDirectory(destDir);

        var conflicts = new List<string>();
        foreach (var entry in new DirectoryInfo(sourceDir).EnumerateFileSystemInfos())
        {
            var dest = Path.Join(destDir, entry.Name);
            if (Path.Exists(dest))
            {
                if (IsRedundantCopy(entry, dest))
                {
                    DeleteFile((FileInfo)entry);
                }
                else
                {
                    conflicts.Add(entry.Name);
                }
                continue;
            }
            Move(entry, dest);
        }

        if (conflicts.Count > 0)
        {
            throw new SymbolicLinkConflictException(
                $"""
                {sourceDir} should be a link to {destDir}, but it's a folder. Its other contents were moved to {destDir}, but both folders have different copies of:
                {string.Join(
                    Environment.NewLine,
                    conflicts.Order(StringComparer.OrdinalIgnoreCase).Select(x => $"  {x}")
                )}
                Delete the copy you don't want of each and run the command again.
                """
            );
        }
    }

    /// <summary>
    /// Files the OS writes into folders it shows, which are in both when both were opened
    /// </summary>
    private static readonly string[] OsFiles = [".DS_Store", "Thumbs.db", "desktop.ini"];

    /// <summary>
    /// The target already has the same file, e.g. an archive copied there, or OS clutter
    /// </summary>
    private static bool IsRedundantCopy(FileSystemInfo entry, string dest)
    {
        if (entry is not FileInfo { LinkTarget: null } source || !File.Exists(dest))
        {
            return false;
        }
        if (OsFiles.Contains(source.Name, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }
        if (source.Length != new FileInfo(dest).Length)
        {
            return false;
        }

        using var a = source.OpenRead();
        using var b = File.OpenRead(dest);
        var bufferA = new byte[1 << 16];
        var bufferB = new byte[1 << 16];
        int read;
        while ((read = a.ReadAtLeast(bufferA, bufferA.Length, throwOnEndOfStream: false)) > 0)
        {
            b.ReadExactly(bufferB, 0, read);
            if (!bufferA.AsSpan(0, read).SequenceEqual(bufferB.AsSpan(0, read)))
            {
                return false;
            }
        }
        return true;
    }

    private static void DeleteFile(FileInfo file)
    {
        file.IsReadOnly = false;
        file.Delete();
    }

    private static void Move(FileSystemInfo entry, string dest)
    {
        // a link is moved as the link itself
        if (entry is FileInfo || entry.LinkTarget is not null)
        {
            if (entry is FileInfo { IsReadOnly: true } file)
            {
                // git writes its objects read-only, which Windows won't delete after a copy
                file.IsReadOnly = false;
            }
            if (entry is FileInfo)
            {
                File.Move(entry.FullName, dest);
            }
            else
            {
                Directory.Move(entry.FullName, dest);
            }
            return;
        }

        try
        {
            Directory.Move(entry.FullName, dest);
        }
        catch (IOException) when (Directory.Exists(entry.FullName) && !Path.Exists(dest))
        {
            // a folder can only be renamed within a drive, so on another drive it's moved file by file
            Directory.CreateDirectory(dest);
            foreach (var child in ((DirectoryInfo)entry).EnumerateFileSystemInfos())
            {
                Move(child, Path.Join(dest, child.Name));
            }
            Directory.Delete(entry.FullName);
        }
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(StripDevicePrefix(path)));

    /// <summary>
    /// Windows link targets can be in the \??\ or \\?\ form, and shares in the \??\UNC\ form
    /// </summary>
    private static string StripDevicePrefix(string path)
    {
        if (!OperatingSystem.IsWindows() || !(path.StartsWith(@"\??\") || path.StartsWith(@"\\?\")))
        {
            return path;
        }
        var rest = path[4..];
        return rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)
            ? @"\\" + rest[4..]
            : rest;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static bool SamePath(string a, string b) => string.Equals(a, b, PathComparison);

    private static bool IsInside(string path, string dir) =>
        path.StartsWith(dir + Path.DirectorySeparatorChar, PathComparison);
}

public class SymbolicLinkConflictException(string message) : IOException(message);
