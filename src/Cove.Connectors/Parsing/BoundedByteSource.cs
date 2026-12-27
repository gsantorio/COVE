using System.Security.Cryptography;
using System.Text;
using Cove.Connectors.Abstractions;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Parsing;

/// <summary>
/// Forward-only view of an untrusted stream. Counts and hashes every byte, enforces the document size limit,
/// strips one leading UTF-8 byte order mark and refuses the document at the first invalid UTF-8 sequence.
/// </summary>
public sealed class BoundedByteSource : IDisposable
{
    private readonly Stream _stream;
    private readonly long _maxBytes;
    private readonly IncrementalHash? _hash;
    private readonly string? _expectedSha256;
    private readonly Decoder _utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true).GetDecoder();
    private char[] _scratch = [];
    private bool _started;
    private bool _ended;

    public BoundedByteSource(Stream stream, AdapterLimits limits, string? expectedSha256 = null)
    {
        _stream = stream;
        _maxBytes = limits.MaxBytes;
        _expectedSha256 = string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim();
        _hash = _expectedSha256 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    }

    public long TotalBytes { get; private set; }

    /// <summary>Reads some bytes into <paramref name="buffer"/> (at least 3 bytes long). Returns 0 only at the end of the stream.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (_ended) return 0;
        if (_started)
        {
            var next = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            return Accept(buffer.Span, next);
        }

        // The byte order mark may arrive split over several short reads.
        _started = true;
        var filled = 0;
        while (filled < 3)
        {
            var read = await _stream.ReadAsync(buffer[filled..], cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            filled += read;
        }
        if (filled == 0) return Accept(buffer.Span, 0);
        Accept(buffer.Span, filled);
        if (!buffer.Span[..filled].StartsWith(Encoding.UTF8.Preamble)) return filled;
        buffer[3..filled].CopyTo(buffer);
        return filled > 3 ? filled - 3 : await ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Compares the digest of everything read with the manifest. Call once the stream is exhausted.</summary>
    public void VerifyDigest()
    {
        if (_hash is null) return;
        if (!string.Equals(Convert.ToHexStringLower(_hash.GetHashAndReset()), _expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer,
                "The file does not match the SHA-256 digest in its manifest. The transfer was incomplete or altered.");
    }

    private int Accept(Span<byte> buffer, int read)
    {
        TotalBytes += read;
        if (TotalBytes > _maxBytes)
            throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file exceeds the maximum permitted size.");
        var bytes = buffer[..read];
        _hash?.AppendData(bytes);
        _ended = read == 0;
        if (_scratch.Length < read + 2) _scratch = new char[read + 2];
        try
        {
            _utf8.GetChars(bytes, _scratch, flush: _ended);
        }
        catch (DecoderFallbackException)
        {
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not valid UTF-8.");
        }
        return read;
    }

    public void Dispose() => _hash?.Dispose();
}
