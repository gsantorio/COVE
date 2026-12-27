using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Cove.Data;

/// <summary>
/// Two values .NET allows and PostgreSQL refuses, put right in one place for every command: a time with an offset is sent as the
/// same moment in UTC, and text loses what UTF-8 text in the database cannot hold (NUL, half of a surrogate pair becomes U+FFFD).
/// Sources send both.
/// </summary>
public sealed class ParameterInterceptor : DbCommandInterceptor
{
    public static readonly ParameterInterceptor Instance = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) { Clean(command); return result; }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { Clean(command); return new(result); }
    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) { Clean(command); return result; }
    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) { Clean(command); return new(result); }
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) { Clean(command); return result; }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) { Clean(command); return new(result); }

    private static void Clean(DbCommand command)
    {
        foreach (DbParameter p in command.Parameters)
            p.Value = p.Value switch
            {
                DateTimeOffset at => at.ToUniversalTime(),
                string text => Text(text),
                IEnumerable<string?> texts => texts.Select(t => t is null ? null : Text(t)).ToArray(),
                IEnumerable<DateTimeOffset> times => times.Select(t => t.ToUniversalTime()).ToArray(),
                var other => other,
            };
    }

    /// <summary>The same string when nothing is wrong with it, which is nearly always.</summary>
    public static string Text(string text)
    {
        if (!text.Contains('\0') && !HasLoneSurrogate(text)) return text;
        return Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text.Replace("\0", "", StringComparison.Ordinal)));
    }

    private static bool HasLoneSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1])) i++;
            else return true;
        }
        return false;
    }
}
