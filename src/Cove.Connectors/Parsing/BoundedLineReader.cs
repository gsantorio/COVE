namespace Cove.Connectors.Parsing;

/// <param name="Bytes">Line content without its terminator. Valid only until the next read. Empty when oversized.</param>
/// <param name="Number">1-based physical line number.</param>
/// <param name="Oversized">The line exceeded the bound. Its content was discarded.</param>
/// <param name="Terminated">False only for a final line without a line feed.</param>
public readonly record struct BoundedLine(ReadOnlyMemory<byte> Bytes, int Number, bool Oversized, bool Terminated)
{
    public bool IsBlank => !Oversized && Bytes.Span.IndexOfAnyExcept((byte)' ', (byte)'\t') < 0;
}

/// <summary>Reads LF or CRLF terminated lines, holding at most one bounded line in memory.</summary>
public sealed class BoundedLineReader(BoundedByteSource source, int maxLineBytes)
{
    private byte[] _buffer = new byte[Math.Min(16 * 1024, Math.Max(16, maxLineBytes + 2))];
    private int _start;
    private int _end;
    private int _number;
    private bool _eof;

    public async ValueTask<BoundedLine?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var scanned = 0;
        var oversized = false;
        while (true)
        {
            var newline = _buffer.AsSpan(_start + scanned, _end - _start - scanned).IndexOf((byte)'\n');
            if (newline >= 0)
            {
                var length = scanned + newline;
                var line = Line(length, oversized, terminated: true);
                _start += length + 1;
                return line;
            }
            scanned = _end - _start;
            if (oversized || scanned > maxLineBytes + 1)
            {
                // Keep skipping to the next line feed without retaining the discarded content.
                oversized = true;
                _start = _end = scanned = 0;
            }
            if (_eof)
            {
                if (scanned == 0 && !oversized) return null;
                var line = Line(scanned, oversized, terminated: false);
                _start = _end;
                return line;
            }
            await FillAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private BoundedLine Line(int length, bool oversized, bool terminated)
    {
        _number++;
        var bytes = _buffer.AsMemory(_start, length);
        if (terminated && length > 0 && bytes.Span[^1] == (byte)'\r') bytes = bytes[..^1];
        oversized |= bytes.Length > maxLineBytes;
        return new BoundedLine(oversized ? default : bytes, _number, oversized, terminated);
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        if (_start > 0)
        {
            _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
            _end -= _start;
            _start = 0;
        }
        if (_buffer.Length - _end < 3) Array.Resize(ref _buffer, _buffer.Length * 2);
        var read = await source.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
        _eof = read == 0;
        _end += read;
    }
}
