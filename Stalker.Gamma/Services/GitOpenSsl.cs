using System.Runtime.InteropServices;

namespace Stalker.Gamma.Services;

/// <summary>
/// libgit2 loads the system's OpenSSL on Linux. Without a version it knows, it crashes the process
/// with a segmentation fault as soon as it opens or creates a repo, so this is checked before it's
/// used. The libgit2 that comes with LibGit2Sharp knows the versions up to 3, and the one the Linux
/// packages are built with also knows 4.
/// </summary>
public static class GitOpenSsl
{
    /// <summary>The names every libgit2 tries to load on Linux</summary>
    private static readonly string[] LibraryNames =
    [
        "libssl.so.1.1",
        "libssl.so.1.0.0",
        "libssl.so.10",
        "libssl.so.3",
    ];

    private const string OpenSsl4 = "libssl.so.4";

    public const string MissingMessage = """
        No OpenSSL that can be used was found, which reading and downloading the GAMMA repos needs.
        Install OpenSSL 3, next to a newer one if you have it, then retry:
          Ubuntu and Debian: sudo apt install libssl3t64
          Others:            your distribution's OpenSSL 3 compatibility package
        """;

    private static readonly Lazy<bool> Available = new(() =>
        IsAvailableOn(
            OperatingSystem.IsLinux(),
            CanLoad,
            () => KnowsOpenSsl4(AppContext.BaseDirectory)
        )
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

    internal static bool IsAvailableOn(
        bool isLinux,
        Func<string, bool> canLoad,
        Func<bool> knowsOpenSsl4
    ) =>
        // it uses the OS's own TLS on Windows and macOS
        !isLinux || LibraryNames.Any(canLoad) || (canLoad(OpenSsl4) && knowsOpenSsl4());

    /// <summary>
    /// Whether the libgit2 in <paramref name="libGit2Dir"/> has OpenSSL 4's name in it, which it
    /// only has when it tries to load it
    /// </summary>
    internal static bool KnowsOpenSsl4(string libGit2Dir) =>
        Directory
            .EnumerateFiles(libGit2Dir, "libgit2-*.so")
            .Any(path => File.ReadAllBytes(path).AsSpan().IndexOf("libssl.so.4"u8) >= 0);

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
