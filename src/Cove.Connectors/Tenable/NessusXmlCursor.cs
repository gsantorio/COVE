using System.Text;
using System.Xml;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>
/// Forward-only XML reading for untrusted exports. No document type definitions, no entity or external reference
/// resolution, bounded depth. Elements nobody asks for are passed over without looking at their text.
/// </summary>
internal sealed class NessusXmlCursor : IDisposable
{
    private readonly TailStream _bytes;
    private readonly StreamReader _text;
    private readonly XmlReader _reader;
    private readonly int _maxDepth;
    private readonly string _rootName;
    private bool _rootSeen;
    private bool _rootClosed;

    public NessusXmlCursor(BoundedByteSource source, AdapterLimits limits, string rootName)
    {
        (_maxDepth, _rootName) = (limits.MaxJsonDepth, rootName);
        _bytes = new TailStream(source);
        // The bytes are decoded as UTF-8 here, whatever the XML declaration claims.
        _text = new StreamReader(_bytes, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false, bufferSize: 16 * 1024);
        _reader = XmlReader.Create(_text, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = limits.MaxBytes,
            MaxCharactersFromEntities = 1024,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            CloseInput = false,
        });
    }

    public int Depth => _reader.Depth;
    public string Name => _reader.LocalName;
    public string? Attribute(string name) => _reader.GetAttribute(name);

    /// <summary>Moves to the root element and checks the declared encoding and format.</summary>
    public async ValueTask OpenAsync(CancellationToken cancellationToken)
    {
        while (await AdvanceAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_reader.NodeType == XmlNodeType.XmlDeclaration)
            {
                if (_reader.GetAttribute("encoding") is { } encoding && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                    throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file declares an encoding other than UTF-8.");
                continue;
            }
            if (_reader.NodeType != XmlNodeType.Element) continue;
            if (_reader.LocalName != _rootName || _reader.NamespaceURI.Length > 0)
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, $"The document root is not {_rootName}.");
            _rootSeen = true;
            return;
        }
    }

    /// <summary>
    /// Moves to the next child element of the element at <paramref name="parentDepth"/>. Returns false at its end.
    /// Anything left unread inside the previous child is passed over.
    /// </summary>
    public async ValueTask<bool> NextChildAsync(int parentDepth, CancellationToken cancellationToken)
    {
        if (_reader.Depth == parentDepth && (_reader.NodeType == XmlNodeType.EndElement || _reader.IsEmptyElement)) return false;
        while (await AdvanceAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == parentDepth) return false;
            if (_reader.NodeType == XmlNodeType.Element && _reader.Depth == parentDepth + 1) return true;
        }
        return false;
    }

    /// <summary>Text directly inside the current element. Null when it is longer than <paramref name="maxLength"/>.</summary>
    public async ValueTask<string?> ReadTextAsync(int maxLength, CancellationToken cancellationToken)
    {
        if (_reader.IsEmptyElement) return "";
        var depth = _reader.Depth;
        var text = new StringBuilder();
        var chunk = new char[Math.Min(4096, maxLength + 1)];
        var tooLong = false;
        while (await AdvanceAsync(cancellationToken).ConfigureAwait(false) &&
               !(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (tooLong || _reader.Depth != depth + 1 || _reader.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA)) continue;
            int read;
            while ((read = await ReadChunkAsync(chunk).ConfigureAwait(false)) > 0)
            {
                text.Append(chunk, 0, read);
                if (text.Length <= maxLength) continue;
                tooLong = true;
                break;
            }
        }
        return tooLong ? null : text.ToString();
    }

    /// <summary>Requires that nothing but white space and comments follows the root element, and reads to the end of the stream.</summary>
    public async ValueTask EndAsync(CancellationToken cancellationToken)
    {
        while (await AdvanceAsync(cancellationToken).ConfigureAwait(false)) { }
        await _bytes.DrainAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<int> ReadChunkAsync(char[] chunk)
    {
        try
        {
            return await _reader.ReadValueChunkAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
        }
        catch (XmlException)
        {
            throw await FailureAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> AdvanceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool more;
        try
        {
            more = await _reader.ReadAsync().ConfigureAwait(false);
        }
        catch (XmlException)
        {
            // The parser's message can quote the document, so it is dropped.
            throw await FailureAsync(cancellationToken).ConfigureAwait(false);
        }
        if (_reader.Depth > _maxDepth)
            throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The document is nested too deeply.");
        if (_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == 0) _rootClosed = true;
        return more;
    }

    /// <summary>A document that started correctly but lacks its closing root tag was cut short. Anything else is malformed.</summary>
    private async ValueTask<AdapterDocumentException> FailureAsync(CancellationToken cancellationToken)
    {
        await _bytes.DrainAsync(cancellationToken).ConfigureAwait(false);
        return _rootSeen && !_rootClosed && !_bytes.EndsWith($"</{_rootName}>")
            ? new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The document ends before it is complete.")
            : new AdapterDocumentException(ErrorCodes.MalformedDocument,
                "The file is not well-formed XML, or it contains a document type definition, which is not permitted.");
    }

    public void Dispose()
    {
        _reader.Dispose();
        _text.Dispose();
    }

    /// <summary>Presents the bounded source as a stream and remembers its last bytes.</summary>
    private sealed class TailStream(BoundedByteSource source) : Stream
    {
        private readonly byte[] _tail = new byte[256];
        private int _length;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Remember(buffer.Span[..read]);
            return read;
        }

        public async ValueTask DrainAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[16 * 1024];
            while (await ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0) { }
        }

        public bool EndsWith(string text) =>
            Encoding.UTF8.GetString(_tail, 0, _length).TrimEnd().EndsWith(text, StringComparison.Ordinal);

        private void Remember(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length >= _tail.Length)
            {
                bytes[^_tail.Length..].CopyTo(_tail);
                _length = _tail.Length;
                return;
            }
            var keep = Math.Min(_length, _tail.Length - bytes.Length);
            _tail.AsSpan(_length - keep, keep).CopyTo(_tail);
            bytes.CopyTo(_tail.AsSpan(keep));
            _length = keep + bytes.Length;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
