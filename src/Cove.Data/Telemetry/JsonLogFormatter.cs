using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Cove.Data.Telemetry;

/// <summary>
/// Writes each log entry as one line of JSON: time, level, service, category, message, trace ID, scope values (site, runId,
/// correlationId) and named values. Everything passes <see cref="LogRedactor"/> here, the one place every entry goes through.
/// </summary>
public sealed class JsonLogFormatter(string service, TimeProvider clock) : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "cove-json";
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "time", "level", "service", "category", "eventId", "message", "traceId", "spanId", "error", "TraceId", "SpanId", "ParentId", "{OriginalFormat}" };

    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = logEntry.Formatter(logEntry.State, logEntry.Exception);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        scopeProvider?.ForEachScope(static (scope, target) => { if (scope is IEnumerable<KeyValuePair<string, object?>> values) foreach (var (k, v) in values) target[k] = Clean(k, v, null, null); }, fields);
        // Exception messages quote rejected values (a duplicate key, a bad field), so they never reach the log, not even inside the message.
        var quoted = Messages(logEntry.Exception);
        if (logEntry.State is IEnumerable<KeyValuePair<string, object?>> state)
            foreach (var (k, v) in state) if (k != "{OriginalFormat}") fields[k] = Clean(k, v, quoted, secret => message = message.Replace(secret, LogRedactor.ForField(k, v), StringComparison.Ordinal));
        foreach (var q in quoted) message = message.Replace(q, LogRedactor.Withheld, StringComparison.Ordinal);

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            json.WriteStartObject();
            json.WriteString("time", clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            json.WriteString("level", logEntry.LogLevel.ToString().ToLowerInvariant());
            json.WriteString("service", service);
            json.WriteString("category", logEntry.Category);
            if (logEntry.EventId.Id != 0) json.WriteNumber("eventId", logEntry.EventId.Id);
            json.WriteString("message", LogRedactor.Text(message));
            if (Activity.Current is { } activity)
            {
                json.WriteString("traceId", activity.TraceId.ToString());
                json.WriteString("spanId", activity.SpanId.ToString());
            }
            foreach (var (name, value) in fields) if (!Reserved.Contains(name)) json.WriteString(name, value);
            if (logEntry.Exception is { } exception) WriteError(json, exception);
            json.WriteEndObject();
        }
        textWriter.Write(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        textWriter.Write('\n');
    }

    private static string? Clean(string name, object? value, IReadOnlyList<string>? quoted, Action<string>? onRemoved)
    {
        if (value is null) return null;
        if (value is Exception exception) return exception.GetType().Name;
        var text = value is string s ? s : value is IEnumerable list and not IFormattable ? string.Join(", ", list.Cast<object?>().Take(20)) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        if (LogRedactor.ForField(name, value) is { } replacement)
        {
            if (text.Length > 0) onRemoved?.Invoke(text);
            return replacement;
        }
        foreach (var q in quoted ?? []) text = text.Replace(q, LogRedactor.Withheld, StringComparison.Ordinal);
        return LogRedactor.Text(text);
    }

    private static List<string> Messages(Exception? exception)
    {
        var found = new List<string>();
        for (var depth = 0; exception is not null && depth < 10; exception = exception.InnerException, depth++) if (exception.Message.Length > 0) found.Add(exception.Message);
        return [.. found.Distinct(StringComparer.Ordinal).OrderByDescending(m => m.Length)];
    }

    /// <summary>Types and stack frames only. Frames name methods, never values.</summary>
    private static void WriteError(Utf8JsonWriter json, Exception exception)
    {
        json.WriteStartObject("error");
        json.WriteString("type", exception.GetType().FullName);
        if (exception is Npgsql.PostgresException sql) json.WriteString("sqlState", sql.SqlState);
        if (exception.InnerException is { } inner)
        {
            json.WriteStartArray("causes");
            for (var depth = 0; inner is not null && depth < 10; inner = inner.InnerException, depth++) json.WriteStringValue(inner is Npgsql.PostgresException s ? $"{s.GetType().FullName} {s.SqlState}" : inner.GetType().FullName);
            json.WriteEndArray();
        }
        if (exception.StackTrace is { } stack) json.WriteString("stack", LogRedactor.Text(stack));
        json.WriteEndObject();
    }
}

/// <summary>Scope of one API request. The site is filled in when access has been resolved, and then shows on every later line, including the one for an unhandled error.</summary>
public sealed class RequestLogScope(string correlationId) : IEnumerable<KeyValuePair<string, object?>>
{
    public string? Site { get; set; }

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
    {
        yield return new("correlationId", correlationId);
        if (Site is not null) yield return new("site", Site);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public static class LogRegistration
{
    /// <summary>Replaces every log provider with the console in COVE's JSON format, so nothing is written around the redaction.</summary>
    public static ILoggingBuilder UseCoveJson(this ILoggingBuilder logging, string service)
    {
        logging.ClearProviders();
        logging.Services.AddSingleton<ConsoleFormatter>(sp => new JsonLogFormatter(service, sp.GetService<TimeProvider>() ?? TimeProvider.System));
        logging.AddConsole();
        // After configuration is bound: a setting must not switch back to a format without redaction.
        logging.Services.PostConfigure<ConsoleLoggerOptions>(o => o.FormatterName = JsonLogFormatter.FormatterName);
        return logging;
    }
}
