using System.Text;
using Cove.Connectors.Abstractions;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Parsing;

/// <param name="Line">1-based physical line on which the record starts.</param>
/// <param name="ErrorCode">Set when the record could not be read. <see cref="Fields"/> is then empty.</param>
/// <param name="Terminated">False only for a final record without a line break.</param>
public sealed record CsvRecord(int Line, IReadOnlyList<string> Fields, string? ErrorCode, bool Terminated)
{
    public bool IsBlank => ErrorCode is null && Fields.Count == 1 && Fields[0].Length == 0;
}

/// <summary>
/// RFC 4180 reader: comma separated, double-quote quoting, CRLF or LF records. A single forward pass over the
/// bytes with fixed bounds per field, record and column count. No regular expressions.
/// </summary>
public sealed class BoundedCsvReader(BoundedByteSource source, AdapterLimits limits, int maxColumns = 256)
{
    private enum State { FieldStart, Plain, Quoted, QuoteInQuoted }

    private readonly byte[] _buffer = new byte[16 * 1024];
    private int _position;
    private int _length;
    private int _line = 1;

    public async ValueTask<CsvRecord?> ReadRecordAsync(CancellationToken cancellationToken)
    {
        var fields = new List<string>();
        var field = new MemoryStream();
        var state = State.FieldStart;
        string? error = null;
        var startLine = _line;
        var recordBytes = 0;
        var carriageReturn = false;

        void EndField()
        {
            if (error is null)
            {
                var text = Encoding.UTF8.GetString(field.GetBuffer(), 0, (int)field.Length);
                if (text.Length > limits.MaxStringLength || fields.Count >= maxColumns) error = ErrorCodes.LimitExceeded;
                else fields.Add(text);
            }
            field.SetLength(0);
            state = State.FieldStart;
        }

        CsvRecord Finish(bool terminated)
        {
            EndField();
            return new CsvRecord(startLine, error is null ? fields : [], error, terminated);
        }

        while (true)
        {
            if (_position == _length)
            {
                _length = await source.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
                _position = 0;
                if (_length == 0)
                {
                    if (state == State.Quoted)
                        throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file ends inside a quoted field.");
                    return recordBytes == 0 ? null : Finish(terminated: false);
                }
            }
            var b = _buffer[_position++];
            recordBytes++;
            if (b == (byte)'\n') _line++;
            // Past the bound, only the quoting state is tracked so that reading resumes at the next record.
            if (recordBytes > limits.MaxLineBytes) error ??= ErrorCodes.LimitExceeded;

            switch (state)
            {
                case State.Quoted when b == (byte)'"':
                    state = State.QuoteInQuoted;
                    break;
                case State.Quoted:
                    Append(b);
                    break;
                case State.QuoteInQuoted when b == (byte)'"':
                    Append(b);
                    state = State.Quoted;
                    break;
                default:
                    if (b == (byte)'\n') return Finish(terminated: true);
                    if (carriageReturn) error ??= ErrorCodes.MalformedRow;
                    if (b == (byte)',') EndField();
                    else if (b == (byte)'\r') carriageReturn = true;
                    else if (b == (byte)'"' && state == State.FieldStart) state = State.Quoted;
                    else
                    {
                        if (b == (byte)'"' || state == State.QuoteInQuoted) error ??= ErrorCodes.MalformedRow;
                        else state = State.Plain;
                        Append(b);
                    }
                    break;
            }
        }

        void Append(byte value)
        {
            if (error is null) field.WriteByte(value);
        }
    }
}
