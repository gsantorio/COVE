using System.Globalization;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Domain.Normalized;

namespace Cove.Connectors.Relay;

/// <summary>Position after the last row returned: the table, and the revision and full key of that row.</summary>
/// <param name="Table">Table being read.</param>
/// <param name="Revision">Revision of the last row, or null when the table has not been started.</param>
/// <param name="Key">Every key column of the last row, as invariant text.</param>
internal sealed record RelayPosition(string Table, long? Revision = null, IReadOnlyList<string>? Key = null);

/// <summary>An open window over <c>From &lt; change_revision &lt;= To</c>.</summary>
internal sealed record RelayWindow(long From, long To, bool Full, RelayPosition Position, long Rows);

/// <summary>
/// Progress of one Relay database. <c>Committed</c> moves only when a window has been read completely.
/// </summary>
internal sealed record RelayCheckpoint(int Version, string DatabaseId, long SchemaVersion, long Committed, string Consistency, RelayWindow? Window)
{
    public const int CurrentVersion = 1;
    public const string Snapshot = "snapshot";
    /// <summary>The database refused snapshot isolation. The next window starts before the committed watermark.</summary>
    public const string Overlap = "overlap";

    public Checkpoint ToCheckpoint() => new(JsonSerializer.Serialize(this, Canonical.Json));

    public static RelayCheckpoint? Parse(Checkpoint? checkpoint)
    {
        if (checkpoint is null) return null;
        RelayCheckpoint? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<RelayCheckpoint>(checkpoint.Json, Canonical.Json);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        return parsed is not null && parsed.IsValid() ? parsed
            : throw new AdapterDocumentException(RelayErrorCodes.InvalidCheckpoint, "The stored checkpoint is not a Relay checkpoint this version can continue from.");
    }

    private bool IsValid()
    {
        if (Version != CurrentVersion || !Guid.TryParse(DatabaseId, out _) || Committed < 0 || Consistency is not (Snapshot or Overlap)) return false;
        if (Window is null) return true;
        if (Window.From < 0 || Window.To < Window.From || Window.Rows < 0 || Window.Position is null) return false;
        if (RelayTable.Find(Window.Position.Table) is not { } table) return false;
        if (Window.Position.Revision is null) return Window.Position.Key is null;
        return Window.Position.Key is { } key && key.Count == table.Keys.Count &&
            table.Keys.Zip(key).All(pair => pair.Second is not null && (!pair.First.Numeric ||
                long.TryParse(pair.Second, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)));
    }
}
