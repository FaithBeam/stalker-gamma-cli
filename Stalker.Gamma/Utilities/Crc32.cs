namespace Stalker.Gamma.Utilities;

/// <summary>
/// The CRC-32 zips have of their files
/// </summary>
public static class Crc32
{
    private static readonly uint[] Table = Enumerable
        .Range(0, 256)
        .Select(i =>
        {
            var value = (uint)i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            }
            return value;
        })
        .ToArray();

    public static async Task<uint> HashFileAsync(
        string path,
        CancellationToken cancellationToken = default
    )
    {
        await using var stream = File.OpenRead(path);
        var buffer = new byte[128 * 1024];
        var crc = uint.MaxValue;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                crc = Table[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
            }
        }
        return ~crc;
    }
}
