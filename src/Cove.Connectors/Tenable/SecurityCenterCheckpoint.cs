using System.Text.Json;
using Cove.Connectors.Abstractions;

namespace Cove.Connectors.Tenable;

/// <summary>
/// Progress marker. Between runs only <see cref="Watermark"/> is set. During a run <see cref="To"/> fixes the window,
/// <see cref="Query"/> counts repository and source-type passes, and <see cref="Offset"/> is the next record of that pass.
/// Times are Unix seconds.
/// </summary>
internal sealed record SecurityCenterCheckpoint
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    /// <summary>Digest of the configured scope.</summary>
    public required string Scope { get; init; }
    /// <summary>End of the last window that was read completely.</summary>
    public long? Watermark { get; init; }
    public bool Full { get; init; }
    public long? From { get; init; }
    public long? To { get; init; }
    public int Query { get; init; }
    public long Offset { get; init; }
    /// <summary>Record count the source stated for this pass. A change means that offsets moved.</summary>
    public long? Total { get; init; }
    public int Restarts { get; init; }
    /// <summary>True when the source kept changing. The watermark then stays where it was.</summary>
    public bool Unstable { get; init; }

    public Checkpoint ToCheckpoint() => new(JsonSerializer.Serialize(this, Domain.Normalized.Canonical.Json));

    /// <summary>Null when there is no usable progress for this scope: the next window then covers all history.</summary>
    public static SecurityCenterCheckpoint? Read(Checkpoint? checkpoint, string scope, int queries)
    {
        if (checkpoint is null || string.IsNullOrWhiteSpace(checkpoint.Json)) return null;
        SecurityCenterCheckpoint? value;
        try
        {
            value = JsonSerializer.Deserialize<SecurityCenterCheckpoint>(checkpoint.Json, Domain.Normalized.Canonical.Json);
        }
        catch (JsonException)
        {
            value = null;
        }
        if (value is not { Version: CurrentVersion, Offset: >= 0, Query: >= 0 })
            throw new AdapterDocumentException(SecurityCenterErrors.InvalidConfig, "The stored checkpoint is not usable. Reset the source to read all history again.");
        return value.Scope == scope && value.Query < queries ? value : null;
    }
}
