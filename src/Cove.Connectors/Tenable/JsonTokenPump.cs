using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Tenable;

/// <summary>
/// Reads JSON of unknown shape one token at a time, holding at most one token. The shared <see cref="JsonStreamCursor"/>
/// needs a known root and materializes whole values, so it cannot pass over an unrecognized layout safely.
/// </summary>
internal sealed class JsonTokenPump(BoundedByteSource source, AdapterLimits limits)
{
    private byte[] _buffer = new byte[16 * 1024];
    private int _start;
    private int _end;
    private bool _eof;
    private bool _any;
    private JsonReaderState _state = new(new JsonReaderOptions { MaxDepth = limits.MaxJsonDepth + 8 });

    public JsonTokenType Type { get; private set; }
    public int Depth { get; private set; }
    /// <summary>Property name or scalar text. Null for structure, JSON null and text longer than permitted.</summary>
    public string? Text { get; private set; }

    /// <summary>Moves to the next token. Returns false after the root value, once the rest of the stream is known to be blank.</summary>
    public async ValueTask<bool> NextAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (TryRead()) return true;
            if (_eof)
            {
                if (_any && _start == _end && Depth == 0 && Type is not (JsonTokenType.StartObject or JsonTokenType.StartArray)) return false;
                throw _any ? new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The document ends before it is complete.")
                    : new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document is empty or is not valid JSON.");
            }
            await FillAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>With the current token at the start of a value, moves to the last token of that value.</summary>
    public async ValueTask SkipAsync(CancellationToken cancellationToken)
    {
        if (Type is not (JsonTokenType.StartObject or JsonTokenType.StartArray)) return;
        var depth = Depth;
        while (await NextAsync(cancellationToken).ConfigureAwait(false) &&
               !(Depth == depth && Type is (JsonTokenType.EndObject or JsonTokenType.EndArray))) { }
    }

    private bool TryRead()
    {
        // The final block matters only for a root scalar, which has no closing token.
        var reader = new Utf8JsonReader(_buffer.AsSpan(_start, _end - _start), isFinalBlock: _eof && !_any && _end > _start, _state);
        try
        {
            if (!reader.Read())
            {
                // Blank space is consumed so that the end of the document is recognizable.
                _start += (int)reader.BytesConsumed;
                _state = reader.CurrentState;
                if (_buffer.AsSpan(_start, _end - _start).IndexOfAnyExcept(" \t\r\n"u8) < 0) _start = _end;
                return false;
            }
            Text = reader.TokenType switch
            {
                JsonTokenType.String or JsonTokenType.PropertyName => Bounded(reader.GetString()!),
                JsonTokenType.Number => Bounded(System.Text.Encoding.UTF8.GetString(reader.ValueSpan)),
                _ => null,
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The document is not valid JSON.");
        }
        if (reader.CurrentDepth >= limits.MaxJsonDepth && reader.TokenType is (JsonTokenType.StartObject or JsonTokenType.StartArray))
            throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The document is nested too deeply.");
        (Type, Depth, _any) = (reader.TokenType, reader.CurrentDepth, true);
        _start += (int)reader.BytesConsumed;
        _state = reader.CurrentState;
        return true;
    }

    private string? Bounded(string text) => text.Length <= limits.MaxStringLength ? text : null;

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        if (_end - _start > limits.MaxLineBytes)
            throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "A single value exceeds the maximum permitted size.");
        if (_start > 0)
        {
            _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
            (_end, _start) = (_end - _start, 0);
        }
        if (_buffer.Length - _end < 3) Array.Resize(ref _buffer, _buffer.Length * 2);
        var read = await source.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
        _eof = read == 0;
        _end += read;
    }
}
