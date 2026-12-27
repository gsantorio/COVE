using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Domain.Normalized;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>
/// Whether a complete export is older than the one a connection's inventory was last compared with. What an older file leaves out may
/// simply be newer than the file, so nothing is retired then. The time comes from the file (<c>exportedAt</c>) and is kept
/// with the run. A file that states none (CSV) is older when it holds an earlier state of a record than an import before it did.
/// </summary>
public static class SnapshotAge
{
    /// <summary>The code of the line on the import that says nothing was retired.</summary>
    public const string Code = "older_snapshot";
    private const string Field = "exportedAt";
    /// <summary>The adapter asks for the time before the tables, so it stands at the very start.</summary>
    private const int Head = 64 * 1024;

    public static async Task<DateTimeOffset?> ExportedAtAsync(Stream document, CancellationToken ct)
    {
        var head = new byte[Head];
        var length = await document.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        return Read(head.AsSpan(0, length));
    }

    private static DateTimeOffset? Read(ReadOnlySpan<byte> head)
    {
        var mark = System.Text.Encoding.UTF8.Preamble;
        var reader = new Utf8JsonReader(head.StartsWith(mark) ? head[mark.Length..] : head, isFinalBlock: false, default);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var found = reader.ValueTextEquals(Field);
                if (!reader.Read()) return null;
                if (found) return reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out var at) ? at.ToUniversalTime() : null;
                if (!reader.TrySkip()) return null;
            }
            return null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The newest export that inventory was compared with. Null when no earlier run recorded one.</summary>
    public static async Task<DateTimeOffset?> LastExportAsync(CoveDbContext db, Guid sourceId, CancellationToken ct) =>
        (await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT max(("ManifestJson"::jsonb ->> 'exportedAt')::timestamptz) AS "Value" FROM "ImportRuns" WHERE "SourceInstanceId" = {sourceId} AND "CompleteSnapshot" AND "Mode" = 'commit'
            """).ToListAsync(ct)).Single();

    /// <summary>What a person reads on the import, or null when the file is not older.</summary>
    public static string? WhyOlder(DateTimeOffset? exported, DateTimeOffset? last, bool olderRows)
    {
        const string Kept = "Nothing was retired, because this file is older than the last complete one.";
        if (exported is { } mine && last is { } newest)
            return mine < newest ? $"{Kept} It was exported on {Time(mine)}, the last complete one on {Time(newest)}. To retire what is gone, send a newer export." : null;
        return olderRows ? $"{Kept} It holds earlier versions of records that are already stored. To retire what is gone, send a newer export." : null;
    }

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";

    /// <summary>The run's manifest with the time of the export it was compared with. An adapter does not see this field.</summary>
    public static string Note(string? manifestJson, DateTimeOffset exportedAt)
    {
        var manifest = JsonNode.Parse(manifestJson ?? "{}")!.AsObject();
        // As fine as the database keeps time, cut off and not rounded: the same file again must not look older than itself.
        manifest[Field] = exportedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        return manifest.ToJsonString(Canonical.Json);
    }
}
