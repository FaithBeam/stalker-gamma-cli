using System.Runtime.InteropServices;

namespace Stalker.Gamma.Services;

/// <summary>
/// libgit2 loads the system's OpenSSL on Linux, but only knows the versions up to 3. Without one
/// of those it crashes the process with a segmentation fault as soon as it opens or creates a
/// repo, so this is checked before it's used. .NET has the same limit, and aborts the process when it
/// first hashes a file.
/// </summary>
public static class GitOpenSsl
{
    /// <summary>The names libgit2 tries to load on Linux</summary>
    private static readonly string[] LibraryNames =
    [
        "libssl.so.1.1",
        "libssl.so.1.0.0",
        "libssl.so.10",
        "libssl.so.3",
    ];

    public const string MissingMessage = """
        OpenSSL 3 (libssl.so.3) wasn't found, which downloading the GAMMA repos and checking files need. A newer OpenSSL can't be used instead.
        Install it next to the one you have, then retry:
          Ubuntu and Debian: sudo apt install libssl3t64
          Others:            your distribution's OpenSSL 3 compatibility package
        """;

    private static readonly Lazy<bool> Available = new(() =>
        IsAvailableOn(OperatingSystem.IsLinux(), CanLoad)
    );

    /// <summary>Whether libgit2 can be used</summary>
    public static bool IsAvailable => Available.Value;

    /// <exception cref="DllNotFoundException">libgit2 would crash</exception>
    public static void EnsureAvailable()
    {
        if (!IsAvailable)
        {
            throw new DllNotFoundException(MissingMessage);
        }
    }

    internal static bool IsAvailableOn(bool isLinux, Func<string, bool> canLoad) =>
        // it uses the OS's own TLS on Windows and macOS
        !isLinux || LibraryNames.Any(canLoad);

    private static bool CanLoad(string name)
    {
        if (!NativeLibrary.TryLoad(name, out var handle))
        {
            return false;
        }
        NativeLibrary.Free(handle);
        return true;
    }
}
