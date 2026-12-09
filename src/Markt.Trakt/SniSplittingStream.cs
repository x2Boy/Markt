using System.Text;

namespace Markt.Trakt;

/// <summary>
/// Wraps the raw network stream and sends the FIRST write (the TLS ClientHello, which contains the site name in clear
/// text) as several small TCP segments, cutting through the site name. Some network filters only look for the name in a
/// single packet and then let the connection through. Everything after the first write is passed through unchanged, and
/// the TLS session itself is completely normal and fully encrypted end to end. Purely local: no server involved.
/// </summary>
public sealed class SniSplittingStream(Stream inner, string host, TimeSpan? gap = null) : Stream
{
    private readonly byte[] _host = Encoding.ASCII.GetBytes(host);
    private readonly TimeSpan _gap = gap ?? TimeSpan.FromMilliseconds(15);
    private bool _firstWriteDone;

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_firstWriteDone) { await inner.WriteAsync(buffer, cancellationToken); return; }
        _firstWriteDone = true;

        var start = 0;
        foreach (var cut in CutPoints(buffer.Span))
        {
            await inner.WriteAsync(buffer.Slice(start, cut - start), cancellationToken);
            await inner.FlushAsync(cancellationToken);
            if (_gap > TimeSpan.Zero) await Task.Delay(_gap, cancellationToken);
            start = cut;
        }
        await inner.WriteAsync(buffer[start..], cancellationToken);
    }

    // Only a TLS handshake record (0x16) is split: after its 5-byte header and again in the middle of the host name.
    private int[] CutPoints(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16 || data[0] != 0x16) return Array.Empty<int>();
        var cuts = new SortedSet<int> { 5 };
        var at = data.IndexOf(_host);
        if (at >= 0 && _host.Length >= 2) cuts.Add(at + _host.Length / 2);
        var length = data.Length; // a span cannot be captured by a lambda
        return cuts.Where(c => c > 0 && c < length).ToArray();
    }

    public override void Write(ReadOnlySpan<byte> buffer) => WriteAsync(buffer.ToArray()).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => inner.Read(buffer);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => inner.ReadAsync(buffer, offset, count, ct);

    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override bool CanRead => inner.CanRead;
    public override bool CanWrite => inner.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync() => inner.DisposeAsync();
}
