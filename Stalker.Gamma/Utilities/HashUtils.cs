using System.Security.Cryptography;
using System.Text;

namespace Stalker.Gamma.Utilities;

public static class HashUtils
{
    public static async Task<string> HashFile(
        string path,
        HashAlgorithmName hashAlgorithmName,
        Action<double>? onProgress = null,
        CancellationToken cancellationToken = default
    )
    {
        using var hasher = IncrementalHash.CreateHash(hashAlgorithmName);
        await using var stream = File.OpenRead(path);
        var fileSize = stream.Length;

        await StreamChunkFast.ChunkAsync(
            stream,
            chunkFunc: args =>
            {
                hasher.AppendData(args.Buffer, 0, args.BytesRead);
                onProgress?.Invoke((double)args.TotalBytesRead / fileSize);
                return Task.CompletedTask;
            },
            cancellationToken: cancellationToken
        );

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    /// <summary>
    /// The id git gives the file's contents as a blob, which is what <c>git hash-object</c> prints
    /// </summary>
    public static async Task<string> GitBlobIdAsync(
        string path,
        CancellationToken cancellationToken = default
    )
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        await using var stream = File.OpenRead(path);
        hasher.AppendData(Encoding.ASCII.GetBytes($"blob {stream.Length}\0"));
        await StreamChunkFast.ChunkAsync(
            stream,
            chunkFunc: args =>
            {
                hasher.AppendData(args.Buffer, 0, args.BytesRead);
                return Task.CompletedTask;
            },
            cancellationToken: cancellationToken
        );
        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }
}
