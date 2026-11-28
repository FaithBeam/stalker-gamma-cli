namespace Stalker.Gamma.Utilities;

/// <summary>
/// Reads a seekable stream from start to end, reporting the fraction read from 0 to 1 at most once
/// per <see cref="ReportEveryBytes"/> and when the end is reached
/// </summary>
internal sealed class ReadProgressStream(Stream inner, Action<double> onProgress) : Stream
{
    private const long ReportEveryBytes = 1024 * 1024;

    private readonly long _length = inner.Length;
    private long _lastReported;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => inner.Position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Report(inner.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer) => Report(inner.Read(buffer));

    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) => Report(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    ) => Report(await inner.ReadAsync(buffer, cancellationToken));

    private int Report(int bytesRead)
    {
        var position = inner.Position;
        if (
            _length > 0
            && (
                position - _lastReported >= ReportEveryBytes
                || (bytesRead == 0 && position != _lastReported)
            )
        )
        {
            _lastReported = position;
            onProgress((double)position / _length);
        }
        return bytesRead;
    }

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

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

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync();
        await base.DisposeAsync();
    }
}
