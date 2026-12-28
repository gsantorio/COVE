using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Parsing;

/// <summary>
/// Walks one JSON document as it arrives. Structure is read token by token; only a single array item or
/// scalar is materialized at a time, bounded by <see cref="AdapterLimits.MaxLineBytes"/>.
/// </summary>
/// <param name="severalDocuments">Documents may follow each other in one file, as in a log with one object on each line.</param>
public sealed class JsonStreamCursor(BoundedByteSource source, AdapterLimits limits, bool severalDocuments = false)
{
    private byte[] _buffer = new byte[16 * 1024];
    private int _start;
    private int _end;
    private bool _eof;
    // The reader's own depth guard is kept above ours so that ours decides, and reports the limit as a limit.
    private JsonReaderState _state = new(new JsonReaderOptions { MaxDepth = limits.MaxJsonDepth + 8, AllowMultipleValues = severalDocuments });

    /// <summary>Consumes the next token, which must be of the expected type.</summary>
    public async ValueTask ExpectAsync(JsonTokenType expected, CancellationToken cancellationToken)
    {
        if ((await NextAsync(cancellationToken).ConfigureAwait(false)).Type != expected)
            throw Malformed("The document does not have the expected structure.");
    }

    /// <summary>Reads the next property name of the current object, or null when the object ends.</summary>
    public async ValueTask<string?> NextPropertyAsync(CancellationToken cancellationToken)
    {
        var (type, text) = await NextAsync(cancellationToken).ConfigureAwait(false);
        return type switch
        {
            JsonTokenType.EndObject => null,
            JsonTokenType.PropertyName => text,
            _ => throw Malformed("The document does not have the expected structure."),
        };
    }

    /// <summary>
    /// Materializes the next complete value, or returns null when the enclosing array ends.
    /// The returned document owns a copy of its bytes and must be disposed.
    /// </summary>
    public async ValueTask<JsonDocument?> NextValueAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (TryReadValue(out var value)) return value;
            await FillAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The first byte of the next document, or null at the end of the file.</summary>
    public async ValueTask<byte?> PeekAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var text = _buffer.AsSpan(_start, _end - _start).IndexOfAnyExcept(" \t\r\n"u8);
            if (text >= 0)
            {
                _start += text;
                // Files of several Windows machines joined into one bring a byte order mark each.
                if (_buffer[_start] != 0xEF) return _buffer[_start];
                while (_end - _start < 3) await FillAsync(cancellationToken).ConfigureAwait(false);
                if (!_buffer.AsSpan(_start, 3).SequenceEqual(System.Text.Encoding.UTF8.Preamble)) return _buffer[_start];
                _start += 3;
                continue;
            }
            _start = _end = 0;
            if (_eof) return null;
            _end = await source.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
            _eof = _end == 0;
        }
    }

    /// <summary>Requires that only white space follows the root value.</summary>
    public async ValueTask EndAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (_buffer.AsSpan(_start, _end - _start).IndexOfAnyExcept(" \t\r\n"u8) >= 0)
                throw Malformed("Unexpected content follows the JSON document.");
            _start = _end = 0;
            if (_eof) return;
            _end = await source.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
            _eof = _end == 0;
        }
    }

    private async ValueTask<(JsonTokenType Type, string? Text)> NextAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (TryReadToken(out var token)) return token;
            await FillAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private bool TryReadToken(out (JsonTokenType, string?) token)
    {
        token = default;
        var reader = new Utf8JsonReader(_buffer.AsSpan(_start, _end - _start), isFinalBlock: false, _state);
        try
        {
            if (!reader.Read()) return false;
            token = (reader.TokenType, reader.TokenType == JsonTokenType.PropertyName ? reader.GetString() : null);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw Malformed("The document is not valid JSON.");
        }
        Consume(ref reader);
        return true;
    }

    private bool TryReadValue(out JsonDocument? value)
    {
        value = null;
        var reader = new Utf8JsonReader(_buffer.AsSpan(_start, _end - _start), isFinalBlock: false, _state);
        try
        {
            if (!reader.Read()) return false;
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                Consume(ref reader);
                return true;
            }
            var first = (int)reader.TokenStartIndex;
            var depth = reader.CurrentDepth;
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                do
                {
                    if (!reader.Read()) return false;
                    if (reader.CurrentDepth > limits.MaxJsonDepth)
                        throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The document is nested too deeply.");
                }
                while (reader.CurrentDepth > depth);
            }
            var bytes = _buffer.AsMemory(_start + first, (int)reader.BytesConsumed - first).ToArray();
            value = JsonDocument.Parse(bytes, SafeJson.Options(limits.MaxJsonDepth));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw Malformed("The document is not valid JSON.");
        }
        Consume(ref reader);
        return true;
    }

    private void Consume(ref Utf8JsonReader reader)
    {
        _start += (int)reader.BytesConsumed;
        _state = reader.CurrentState;
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        if (_eof)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The document ends before it is complete.");
        if (_end - _start > limits.MaxLineBytes)
            throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "A single row exceeds the maximum permitted size.");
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

    private static AdapterDocumentException Malformed(string message) => new(ErrorCodes.MalformedDocument, message);
}
